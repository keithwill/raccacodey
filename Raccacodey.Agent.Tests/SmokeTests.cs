using System.Reflection;

namespace Raccacodey.Agent.Tests;

/// <summary>
/// Shows that tests are found and that the engine's assembly is there to be tested.
/// </summary>
public class SmokeTests
{
    [Test]
    public void EngineAssemblyLoads()
    {
        var assembly = Assembly.Load("Raccacodey.Agent");

        Assert.That(assembly.GetName().Name, Is.EqualTo("Raccacodey.Agent"));
    }
}
