using System.Reflection;

namespace DisplayCore.Core.Tests;

[TestClass]
public sealed class ArchitectureTests
{
    [TestMethod]
    public void Core_does_not_reference_ui_or_windows_platform_projects()
    {
        var referencedAssemblies = Assembly.Load("DisplayCore.Core")
            .GetReferencedAssemblies()
            .Select(assembly => assembly.Name)
            .ToArray();

        CollectionAssert.DoesNotContain(referencedAssemblies, "DisplayCore.App");
        CollectionAssert.DoesNotContain(referencedAssemblies, "DisplayCore.Platform.Windows");
    }
}
