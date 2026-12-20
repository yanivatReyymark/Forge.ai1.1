using System.Collections;
using System.Collections.Generic;
using UnityEngine;


public class FreeCamera : MonoBehaviour
{
    public float movmentSpeed = 10.0f;
    public float mouseSensativity = 10.0f;

    private float horizontalAngle;
    private float verticalAngle;

    private Vector2 holdPosition;
    private float holdHorizontalAngle;
    private float holdVerticalAngle;

    // Update is called once per frame
    void FixedUpdate()
    {
        float orginalMovementSpeed = movmentSpeed;

        if (Input.GetKey(KeyCode.LeftShift))
            movmentSpeed *= 10.0f;

        if (Input.GetKey(KeyCode.W))
            transform.position += transform.forward * movmentSpeed * Time.fixedDeltaTime;

        if (Input.GetKey(KeyCode.S))
            transform.position -= transform.forward * movmentSpeed * Time.fixedDeltaTime;

        if (Input.GetKey(KeyCode.D))
            transform.position += transform.right * movmentSpeed * Time.fixedDeltaTime;

        if (Input.GetKey(KeyCode.A))
            transform.position -= transform.right * movmentSpeed * Time.fixedDeltaTime;

        movmentSpeed = orginalMovementSpeed;
    }

    private void Update()
    {
        if (Input.GetMouseButtonDown(0))
        {
            holdHorizontalAngle = horizontalAngle;
            holdVerticalAngle   = verticalAngle;
            holdPosition = Input.mousePosition;
        }

        if (Input.GetMouseButton(0))
        {
            float deltaX = Input.mousePosition.x - holdPosition.x;
            float deltaY = Input.mousePosition.y - holdPosition.y;

            horizontalAngle = holdHorizontalAngle + deltaX * mouseSensativity;
            verticalAngle   = holdVerticalAngle + deltaY * mouseSensativity;

            transform.eulerAngles = new Vector3(-verticalAngle, horizontalAngle, 0.0f);
        }
    }
}
