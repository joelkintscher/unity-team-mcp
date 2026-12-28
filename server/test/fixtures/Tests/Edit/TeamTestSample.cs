using NUnit.Framework;

public class TeamTestSample
{
    [Test] public void Good() => Assert.AreEqual(4, 2 + 2);
    [Test] public void Bad() => Assert.AreEqual(5, 2 + 2);
}
