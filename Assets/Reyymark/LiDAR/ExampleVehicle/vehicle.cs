using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class vehicle : MonoBehaviour
{
    public Rigidbody frontAxis;
    public Rigidbody backAxis;
    public GameObject t;
    public float torue = 4.0f;

    // Start is called before the first frame update
    void Start()
    {
        
    }

    private float steeringAngle = 0.0f;
    private float lastFlipTime = 0.0f;
    // Update is called once per frame
    void FixedUpdate()
    {
        Rigidbody[] rigidbodies = GetComponentsInChildren<Rigidbody>();
        foreach(Rigidbody rigidbody in rigidbodies)
            rigidbody.maxAngularVelocity = 500.0f;
        
        if (Input.GetKey(KeyCode.W))
            backAxis.AddTorque(-torue * backAxis.transform.up);
        if (Input.GetKey(KeyCode.S))
            backAxis.AddTorque(0.5f * torue * backAxis.transform.up);

        if (Input.GetKey(KeyCode.D))
            steeringAngle += 150.0f * Time.deltaTime;
        if (Input.GetKey(KeyCode.A))
            steeringAngle -= 150.0f * Time.deltaTime;

        steeringAngle -= steeringAngle * 3.0f * Time.deltaTime;

        steeringAngle = Mathf.Clamp(steeringAngle, -28.0f, 28.0f);

        ConfigurableJoint configurableJoint = frontAxis.GetComponent<ConfigurableJoint>();
        
        frontAxis.transform.localRotation = Quaternion.AngleAxis(steeringAngle, Vector3.right);



        //Flip

        if(Input.GetKeyDown(KeyCode.F) && (Time.time - lastFlipTime) > 1.0f)
        {
            transform.position = transform.position + 1.5f * Vector3.up;
            transform.eulerAngles = new Vector3(0.0f, transform.eulerAngles.y, 0.0f);
            lastFlipTime = Time.time;
        }
    }
}
