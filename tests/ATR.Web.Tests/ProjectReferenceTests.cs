using System.Reflection;
using System.Xml.Linq;
using ATR.Web.Platform.Access;
using ATR.Web.PlatformModel.Types;
using ATR.Web.ServiceModel.Types;

namespace ATR.Web.Tests;

/// <summary>
/// What the platform projects reference. <c>ATR.Web.PlatformModel</c> and <c>ATR.Web.Platform</c> hold what has no
/// ATR type, so neither references a project that has one: the model references no project, and the platform the
/// model alone. A model of a feature references the platform's model alone, which ContractTests holds for the
/// assembly as well. The project files are read beside the assemblies, since the compiler leaves a reference no
/// code uses out of an assembly.
/// </summary>
[TestFixture]
public sealed class ProjectReferenceTests
{
    private const string PlatformModel = "ATR.Web.PlatformModel";
    private const string Platform = "ATR.Web.Platform";
    private const string ServiceModel = "ATR.Web.ServiceModel";

    private static IEnumerable<string?> RepositoryReferences(Assembly assembly) => assembly.GetReferencedAssemblies()
        .Select(reference => reference.Name)
        .Where(name => name is not null && name.StartsWith("ATR.", StringComparison.Ordinal));

    private static IEnumerable<string> ProjectReferences(string project) =>
        XDocument.Load(Path.Combine(RepositoryPaths.Root, "src", project, project + ".csproj"))
            .Descendants("ProjectReference")
            .Select(reference => Path.GetFileNameWithoutExtension(reference.Attribute("Include")!.Value.Replace('\\', '/')));

    [Test]
    public void ThePlatformModelReferencesNoProject()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(typeof(IHasResponseStatus).Assembly.GetName().Name, Is.EqualTo(PlatformModel));
            Assert.That(RepositoryReferences(typeof(IHasResponseStatus).Assembly), Is.Empty);
            Assert.That(ProjectReferences(PlatformModel), Is.Empty);
        }
    }

    [Test]
    public void ThePlatformReferencesItsModelAlone()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(typeof(AccessGate).Assembly.GetName().Name, Is.EqualTo(Platform));
            Assert.That(RepositoryReferences(typeof(AccessGate).Assembly), Is.EqualTo(new[] { PlatformModel }));
            Assert.That(ProjectReferences(Platform), Is.EqualTo(new[] { PlatformModel }));
        }
    }

    [Test]
    public void AFeaturesModelReferencesThePlatformModelAlone()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(typeof(AtrVerdict).Assembly.GetName().Name, Is.EqualTo(ServiceModel));
            Assert.That(RepositoryReferences(typeof(AtrVerdict).Assembly), Is.EqualTo(new[] { PlatformModel }));
            Assert.That(ProjectReferences(ServiceModel), Is.EqualTo(new[] { PlatformModel }));
        }
    }
}
