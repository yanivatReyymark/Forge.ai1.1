using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class FolowingCamera : MonoBehaviour
{
    public Transform target;
    public float convergeRate = 0.5f;
    private Vector3 displacement;
    private float forward;
    private float y;

    void Start()
    {
        displacement = transform.position - target.position;
        forward = Vector3.Dot(displacement,  (target.forward - target.forward.y * Vector3.up).normalized);
        y = transform.position.y;
    }

    // Update is called once per frame
    void FixedUpdate()
    {
        transform.position = target.position + forward * (target.forward - target.forward.y * Vector3.up).normalized;
        transform.position = new Vector3(transform.position.x, y, transform.position.z);
        transform.LookAt(target.position, Vector3.up);
    }
}
