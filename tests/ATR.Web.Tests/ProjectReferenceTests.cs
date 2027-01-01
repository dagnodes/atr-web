using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using ATR.Web.Eye;
using ATR.Web.Hosting;
using ATR.Web.Platform.Access;
using ATR.Web.PlatformModel.Types;
using ATR.Web.ServiceModel.Types;
using DagNodes.ATR.Contracts.Records;
using Microsoft.AspNetCore.Http;

namespace ATR.Web.Tests;

/// <summary>
/// What the projects reference. <c>ATR.Web.PlatformModel</c> and <c>ATR.Web.Platform</c> hold what has no ATR type, so
/// neither references a project that has one: the model references no project, and the platform the model alone.
/// <c>ATR.Web.Hosting</c> references the platform alone. A model of a feature references the platform's model alone,
/// which ContractTests holds for the assembly as well. <c>DagNodes.ATR.Contracts</c>, under <c>libs/atr-bindings</c>,
/// references .NET's own assemblies and nothing else, so a program that is not a web host can read a record with it.
/// The project files are read beside the assemblies, since the compiler leaves a reference no code uses out of an
/// assembly.
/// </summary>
/// <remarks>
/// <para>The backend does not start a process, and the last tests hold the part of that rule a binary shows. No
/// assembly of this repository that ATR Web Eye is published with references the assembly of <see cref="Process"/>,
/// without which its code names neither that type nor <see cref="ProcessStartInfo"/>. And ATR Web Eye is published
/// without the two libraries that start ATR's commands, whether it references them or a dependency does:
/// <c>DagNodes.ATR.Bindings</c>, the typed command invocation, and the interoperability library under it.
/// <c>DagNodes.ATR.Contracts</c> is the half of <c>libs/atr-bindings</c> a web host may reference.</para>
/// <para>These tests read references. They separate the projects and isolate nothing while the service runs: what
/// the running service may do is the unit's sandbox to restrict.</para>
/// </remarks>
[TestFixture]
public sealed class ProjectReferenceTests
{
    private const string PlatformModel = "ATR.Web.PlatformModel";
    private const string Platform = "ATR.Web.Platform";
    private const string Hosting = "ATR.Web.Hosting";
    private const string ServiceModel = "ATR.Web.ServiceModel";
    private const string Contracts = "DagNodes.ATR.Contracts";

    /// <summary>The directory of .NET's own assemblies, and the one of ASP.NET Core's, as this process loaded
    /// them.</summary>
    private static readonly string DotNet = Path.GetDirectoryName(typeof(object).Assembly.Location)!;

    private static readonly string AspNetCore = Path.GetDirectoryName(typeof(HttpContext).Assembly.Location)!;

    /// <summary>The names of ATR Web Eye and of its installation: its units and account, its directories, its
    /// project.</summary>
    private static readonly string[] NamesOfAnApplication =
        ["ATR Web Eye", "ATR.Web.Eye", "atr-web-eye", "atr-web/eye", "atr-eye"];

    /// <summary>The sources a person writes in a platform directory: not a build's output, and not the client the
    /// OpenAPI document generates.</summary>
    private static IEnumerable<string> PlatformSources(params string[] directory) => Directory
        .EnumerateFiles(Path.Combine([RepositoryPaths.Root, .. directory]), "*", SearchOption.AllDirectories)
        .Where(path => Path.GetExtension(path) is ".cs" or ".csproj" or ".ts" or ".css")
        .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj" or "api"));

    private static IEnumerable<string?> RepositoryReferences(Assembly assembly) => assembly.GetReferencedAssemblies()
        .Select(reference => reference.Name)
        .Where(name => name is not null
            && (name.StartsWith("ATR.", StringComparison.Ordinal) || name.StartsWith("DagNodes.", StringComparison.Ordinal)));

    /// <summary>A project's file: under <c>src/</c>, and under <c>libs/atr-bindings/src/</c> for the library's.</summary>
    private static XDocument ProjectFile(string project) => XDocument.Load(Path.Combine(RepositoryPaths.Root,
        project == Contracts ? Path.Combine("libs", "atr-bindings", "src") : "src", project, project + ".csproj"));

    private static IEnumerable<string> ProjectReferences(string project) => ProjectFile(project)
        .Descendants("ProjectReference")
        .Select(reference => Path.GetFileNameWithoutExtension(reference.Attribute("Include")!.Value.Replace('\\', '/')));

    private static List<string> References(Assembly assembly) =>
        [.. assembly.GetReferencedAssemblies().Select(reference => reference.Name!)];

    private static bool IsIn(string directory, string assembly) => File.Exists(Path.Combine(directory, assembly + ".dll"));

    /// <summary>The projects of this repository ATR Web Eye is published with, itself among them, as the dependency
    /// file its build writes lists them, and the library's assemblies in either form. The file names a project the
    /// host references even where no code uses it.</summary>
    private static List<string> ProjectsOfAtrWebEye() =>
        [.. LibrariesOfAtrWebEye("project").Concat(LibrariesOfAtrWebEye("package").Where(IsTheLibrarys)).Order(StringComparer.Ordinal)];

    /// <summary>True for an assembly of <c>libs/atr-bindings</c>. It is counted with the projects whether ATR Web Eye
    /// takes it as a project or, once a package replaces the directory, as a package of the same name, so the
    /// tests over <see cref="ProjectsOfAtrWebEye"/> keep reading it after that change.</summary>
    private static bool IsTheLibrarys(string library) => library.StartsWith("DagNodes.ATR.", StringComparison.Ordinal);

    private static JsonDocument DependencyFileOfAtrWebEye() => JsonDocument.Parse(
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, typeof(Program).Assembly.GetName().Name + ".deps.json")));

    /// <summary>The libraries of one type, <c>project</c> or <c>package</c>, in ATR Web Eye's dependency file, which
    /// lists what the host references and what each of those references in turn.</summary>
    private static List<string> LibrariesOfAtrWebEye(string type)
    {
        using var document = DependencyFileOfAtrWebEye();
        return [.. document.RootElement.GetProperty("libraries").EnumerateObject()
            .Where(library => library.Value.GetProperty("type").GetString() == type)
            .Select(library => library.Name[..library.Name.IndexOf('/', StringComparison.Ordinal)])
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>The assemblies ATR Web Eye is published with, by file name without <c>.dll</c>: the runtime assets of
    /// every library in its dependency file. A package's name need not be the name of an assembly it carries.</summary>
    private static List<string> RuntimeAssembliesOfAtrWebEye()
    {
        using var document = DependencyFileOfAtrWebEye();
        return [.. document.RootElement.GetProperty("targets").EnumerateObject().Single().Value.EnumerateObject()
            .Where(library => library.Value.TryGetProperty("runtime", out _))
            .SelectMany(library => library.Value.GetProperty("runtime").EnumerateObject())
            .Select(asset => Path.GetFileNameWithoutExtension(asset.Name))
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>True for a library that starts ATR's commands: the bindings, and the interoperability library,
    /// whose name is not settled beyond that word.</summary>
    private static bool StartsCommands(string library) =>
        library.Equals("DagNodes.ATR.Bindings", StringComparison.OrdinalIgnoreCase)
        || library.StartsWith("DagNodes.ATR.Bindings.", StringComparison.OrdinalIgnoreCase)
        || library.Contains("Interoperability", StringComparison.OrdinalIgnoreCase);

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

    /// <summary>The hosting is how every application is installed, and it references the platform alone: it
    /// composes the platform's registrations and holds no type of a feature.</summary>
    [Test]
    public void TheHostingReferencesThePlatformAlone()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(typeof(WebInstallation).Assembly.GetName().Name, Is.EqualTo(Hosting));
            Assert.That(RepositoryReferences(typeof(WebInstallation).Assembly), Is.EqualTo(new[] { Platform }));
            Assert.That(ProjectReferences(Hosting), Is.EqualTo(new[] { Platform }));
        }
    }

    /// <summary>The platform and the hosting are what any application needs, so their sources name none: an
    /// application states its units and its directory (<c>WebInstallation</c>), and a start-up message names them
    /// from there.</summary>
    [Test]
    public void ThePlatformNamesNoApplication()
    {
        var sources = PlatformSources("src", Platform)
            .Concat(PlatformSources("src", PlatformModel))
            .Concat(PlatformSources("src", Hosting))
            .Concat(PlatformSources("src", "ATR.Web.Client", "projects", "platform", "src"))
            .ToList();
        var naming = sources
            .Where(path => NamesOfAnApplication.Any(name => File.ReadAllText(path).Contains(name, StringComparison.Ordinal)))
            .Select(path => Path.GetRelativePath(RepositoryPaths.Root, path));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(sources, Has.Count.GreaterThan(30), "the platform's sources were found");
            Assert.That(naming, Is.Empty);
        }
    }

    [Test]
    public void AFeaturesModelReferencesThePlatformModelAlone()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(typeof(AtrReportVerdict).Assembly.GetName().Name, Is.EqualTo(ServiceModel));
            Assert.That(RepositoryReferences(typeof(AtrReportVerdict).Assembly), Is.EqualTo(new[] { PlatformModel }));
            Assert.That(ProjectReferences(ServiceModel), Is.EqualTo(new[] { PlatformModel }));
        }
    }

    [Test]
    public void TheContractsReferenceDotNetAlone()
    {
        var assembly = typeof(RecordStream).Assembly;
        var project = ProjectFile(Contracts);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(assembly.GetName().Name, Is.EqualTo(Contracts));
            Assert.That(References(assembly), Is.Not.Empty);
            Assert.That(References(assembly).Where(name => !IsIn(DotNet, name)), Is.Empty);
            Assert.That(References(assembly).Where(name => IsIn(AspNetCore, name)), Is.Empty);
            Assert.That(project.Root!.Attribute("Sdk")!.Value, Is.EqualTo("Microsoft.NET.Sdk"));
            Assert.That(project.Descendants().Select(element => element.Name.LocalName),
                Has.None.AnyOf("ProjectReference", "PackageReference", "FrameworkReference", "Reference"));

            // The same questions find ASP.NET Core in the platform, which is built on it.
            Assert.That(AspNetCore, Is.Not.EqualTo(DotNet));
            Assert.That(References(typeof(AccessGate).Assembly).Where(name => IsIn(AspNetCore, name)), Is.Not.Empty);
            Assert.That(References(typeof(AccessGate).Assembly).Where(name => !IsIn(DotNet, name)), Is.Not.Empty);
        }
    }

    [Test]
    public void AtrWebEyeIsPublishedWithTheseProjects()
    {
        Assert.That(ProjectsOfAtrWebEye(), Is.EqualTo(new[]
        {
            "ATR.Web.Eye", Hosting, Platform, PlatformModel, "ATR.Web.ServiceInterface", ServiceModel, Contracts,
        }));
    }

    [Test]
    public void NoAssemblyOfThisRepositoryThatAtrWebEyeLoadsReferencesTheAssemblyOfProcess()
    {
        // Named through the type, so this assembly references it and shows that the question finds a reference.
        var process = typeof(Process).Assembly.GetName().Name!;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(process, Is.EqualTo("System.Diagnostics.Process"));
            Assert.That(References(typeof(ProjectReferenceTests).Assembly), Does.Contain(process));
            foreach (var project in ProjectsOfAtrWebEye())
            {
                Assert.That(References(Assembly.Load(new AssemblyName(project))), Does.Not.Contain(process), project);
            }
        }
    }

    [TestCase("DagNodes.ATR.Bindings", true)]
    [TestCase("dagnodes.atr.bindings", true)]
    [TestCase("DagNodes.ATR.Bindings.Shell", true)]
    [TestCase("DagNodes.Interoperability.Core", true)]
    [TestCase("DagNodes.ATR.Interoperability.Core", true)]
    [TestCase("DagNode.NDF.Interoperability.Core", true)]
    [TestCase("DagNodes.ATR.Contracts", false)]
    [TestCase("DagNodes.ATR.BindingsModel", false)]
    [TestCase("Serilog", false)]
    public void ALibraryThatStartsCommandsIsToldByItsName(string library, bool expected)
    {
        Assert.That(StartsCommands(library), Is.EqualTo(expected));
    }

    [Test]
    public void AtrWebEyeIsPublishedWithoutALibraryThatStartsCommands()
    {
        var packages = LibrariesOfAtrWebEye("package");
        var assemblies = RuntimeAssembliesOfAtrWebEye();
        using (Assert.EnterMultipleScope())
        {
            // The file lists the packages a package brings in, so a dependency of a dependency is read here too,
            // and the assemblies each one carries, so a package of another name does not bring the bindings in.
            Assert.That(packages, Does.Contain("Serilog.AspNetCore").And.Contain("Serilog"));
            Assert.That(assemblies, Does.Contain("Serilog").And.Contain(Contracts).And.Contain(Platform));
            Assert.That(packages.Concat(ProjectsOfAtrWebEye()).Concat(assemblies).Where(StartsCommands), Is.Empty);
            foreach (var project in ProjectsOfAtrWebEye())
            {
                Assert.That(References(Assembly.Load(new AssemblyName(project))).Where(StartsCommands), Is.Empty, project);
            }
        }
    }
}
