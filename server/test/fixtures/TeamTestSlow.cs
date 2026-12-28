using UnityEngine;

/// <summary>Slow and wasteful on purpose, for the profiler.</summary>
public class TeamTestSlow : MonoBehaviour
{
    private float sum;

    private void Update()
    {
        for (var i = 0; i < 100000; i++) sum += Mathf.Sqrt(i);
        var waste = new byte[10000];
        waste[0] = 1;
    }
}
