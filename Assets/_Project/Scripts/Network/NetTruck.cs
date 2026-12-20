using Ezereal;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

public class NetTruck : NetworkBehaviour
{
    public NetworkVariable<FixedString32Bytes> truckName = new NetworkVariable<FixedString32Bytes>(writePerm: NetworkVariableWritePermission.Server);
    public EzerealCarController truckController;


    [Header("Romote Control")]
    public float remoteTimeout = 5.0f;
    public GameObject remotedAlert;


    public override void OnNetworkSpawn()
    {
        if (IsOwner)
        {
            NetworkUIController networkUIController = FindAnyObjectByType<NetworkUIController>(UnityEngine.FindObjectsInactive.Include);
            if(networkUIController != null)
                SetTruckNameServerRpc(networkUIController.truckName);
            else
                SetTruckNameServerRpc("Truck_" + OwnerClientId);
        }
    }

    [ServerRpc]
    public void SetTruckNameServerRpc(string name)
    {
        truckName.Value = name;
    }

    public static NetTruck FindTruckByName(string name)
    {
        if (NetworkManager.Singleton == null)
            return null;

        foreach (var netObj in NetworkManager.Singleton.SpawnManager.SpawnedObjectsList)
        {
            NetTruck truck = netObj.GetComponent<NetTruck>();

            if (truck != null && truck.truckName.Value.ToString() == name)
            {
                return truck;
            }
        }

        return null;
    }


    public void SubmitTruckInput(EzerealCarInputState input, ulong targetClientId)
    {
        SendTruckInputServerRpc(input, targetClientId);
    }

    [ServerRpc(RequireOwnership = false, Delivery = RpcDelivery.Unreliable)]
    private void SendTruckInputServerRpc(EzerealCarInputState state, ulong targetClientId)
    {
        var clientRpcParams = new ClientRpcParams
        {
            Send = new ClientRpcSendParams
            {
                TargetClientIds = new[] { targetClientId }
            }
        };

        ForwardInputClientRpc(state, clientRpcParams);
    }


    private float lastRemoteConnection = 0.0f;

    [ClientRpc]
    private void ForwardInputClientRpc(EzerealCarInputState input, ClientRpcParams rpcParams = default)
    {
        if (!IsOwner) //Ensure this run only on the gameobject whitch is the client player object
            return;

        // Apply to the correct vehicle locally

        if (truckController.isRemoted == false)
        {
            truckController.isRemoted = true;
            remotedAlert.gameObject.SetActive(true);
        }

        truckController.SetCurrentAccelerationValue(input.currentAccelerationValue);
        truckController.SetTargetSteerAngle(input.targetSteerAngle);
        truckController.SetCurrentBrakeValue(input.currentBrakeValue);
        truckController.SetCurrentHandbrakeValue(input.currentHandbrakeValue);
        truckController.SetGear(input.currentGear);

        lastRemoteConnection = Time.realtimeSinceStartup;
    }

    private void Update()
    {
        if (IsOwner && truckController.isRemoted)
        {
            if (Time.realtimeSinceStartup - lastRemoteConnection > remoteTimeout)
            {
                truckController.isRemoted = false;
                remotedAlert.gameObject.SetActive(false);
            } 
        }
    }
}