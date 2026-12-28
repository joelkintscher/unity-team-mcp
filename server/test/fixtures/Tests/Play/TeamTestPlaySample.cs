using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

public class TeamTestPlaySample
{
    [UnityTest]
    public IEnumerator Later()
    {
        yield return null;
        Assert.IsTrue(Application.isPlaying);
    }
}
