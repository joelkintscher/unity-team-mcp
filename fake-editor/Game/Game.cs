using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>A tiny game for the tests to work on.</summary>
public class Player : MonoBehaviour
{
    public enum Mode { Walk, Run, Fly }
    [Serializable] public class Stats { public int armor = 1; public float[] bonus = new float[0]; }

    public float speed = 5;
    public int health = 100;
    public Mode mode;
    public LayerMask ground;
    public Color tint;
    public string title = "Hero";
    public Vector3[] waypoints = new Vector3[0];
    public List<Stats> stats = new List<Stats>();
    public Stats own = new Stats();
    [SerializeField] private GameObject weapon;
    [SerializeField] private Rigidbody body;
    [HideInInspector] public int secret;
    private int frames;

    private void Update()
    {
        frames++;
        if (FakeInput.Keys.Contains("d")) transform.localPosition += new Vector3(1, 0, 0);
        if (FakeInput.Keys.Contains("k")) health -= 1;
    }
}

public class Faulty : MonoBehaviour { private void Start() => throw new InvalidOperationException("boom"); }
[RequireComponent(typeof(Rigidbody))] public class Jumper : MonoBehaviour { }
public class GraphicRaycaster : MonoBehaviour { }
public class WeaponData : ScriptableObject { public int damage = 1; public Sprite icon; public GameObject model; }

namespace Tools
{
    public static class Baker
    {
        private static string Bake(int times, Vector3 at, string label = "none")
        {
            Debug.Log($"baking {label}");
            return $"{times}x at {at.y}";
        }
        public static void Fail() => throw new InvalidOperationException("no light");
    }
}
