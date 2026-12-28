using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

public class TeamTestHero : MonoBehaviour
{
    public enum Mode { Idle, Run }

    public float speed = 5;
    public Mode mode;
    public Color tint = Color.white;
    public Vector3[] waypoints;
    public Transform target;
    [SerializeField] private int health = 100;
    public bool faulty;

    private void Start()
    {
        if (faulty) Debug.LogError("boom " + health);
    }

    private void Update()
    {
#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current != null && Keyboard.current.dKey.isPressed) transform.position += Vector3.right * speed * Time.deltaTime;
#endif
    }
}
