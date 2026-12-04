using System.Xml.Linq;

namespace ChatGPTDesktopManager.Architecture.Tests;

public sealed class ProjectReferenceTests
{
    [Theory]
    [InlineData("Core")]
    [InlineData("Application", "Core")]
    [InlineData("Windows", "Application", "Core")]
    [InlineData("App", "Application", "Windows")]
    public void Product_project_has_only_its_declared_dependencies(string name, params string[] references)
    {
        const string prefix = "ChatGPTDesktopManager.";
        var project = Path.Combine(AppContext.BaseDirectory, "ProjectGraph", prefix + name + ".csproj");
        Assert.True(File.Exists(project), $"Expected project file at {project}.");
        var actual = XDocument.Load(project).Descendants("ProjectReference")
            .Select(element => (string?)element.Attribute("Include"))
            .Select(path => Path.GetFileNameWithoutExtension(path?.Replace('\\', '/')))
            .Order(StringComparer.Ordinal);
        Assert.Equal(references.Select(reference => prefix + reference).Order(StringComparer.Ordinal), actual);
    }
}
