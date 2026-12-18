using System.Reflection;
using ATR.Web.PlatformModel.Types;
using ATR.Web.ServiceModel.Types;

namespace ATR.Web.Tests;

/// <summary>The model rules of CLAUDE.md, "API contract", over every public type of one model assembly:
/// <c>ATR.Web.PlatformModel</c>, which holds the envelope's types and references no project, and
/// <c>ATR.Web.ServiceModel</c>, which references that one alone.</summary>
[TestFixtureSource(nameof(Models))]
[Category("Contract")]
public sealed class ContractTests(string model)
{
    private const string PlatformModel = "ATR.Web.PlatformModel";
    private const string ServiceModel = "ATR.Web.ServiceModel";

    private static readonly string[] Models = [PlatformModel, ServiceModel];

    private static readonly Assembly PlatformModelAssembly = typeof(IHasResponseStatus).Assembly;

    private readonly Assembly _assembly = model == PlatformModel ? PlatformModelAssembly : typeof(AtrReportVerdict).Assembly;

    /// <summary>The assemblies whose types a property of this model may have: its own, and for a model of
    /// a feature the platform's.</summary>
    private Assembly[] ModelAssemblies => [.. new[] { _assembly, PlatformModelAssembly }.Distinct()];

    private Type[] Types => _assembly.GetExportedTypes();

    private IEnumerable<Type> Classes => Types.Where(type => type.IsClass);

    private static readonly HashSet<Type> ScalarTypes =
    [
        typeof(bool), typeof(int), typeof(long), typeof(double), typeof(decimal), typeof(string), typeof(DateTimeOffset),
    ];

    [Test]
    public void TheAssemblyIsTheOneNamed() => Assert.That(_assembly.GetName().Name, Is.EqualTo(model));

    [Test]
    public void TheAssemblyReferencesTheRuntimeAndNoProjectButThePlatformModel()
    {
        var references = _assembly.GetReferencedAssemblies().Select(reference => reference.Name).ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(references.Where(name => name != PlatformModel),
                Is.All.Matches<string?>(name => name is not null && name.StartsWith("System", StringComparison.Ordinal)));
            // The envelope's types are the platform's, so a feature's model references it; the platform's own model
            // references nothing.
            Assert.That(references.Contains(PlatformModel), Is.EqualTo(model == ServiceModel));
        }
    }

    [Test]
    public void TheOnlyInterfaceIsIHasResponseStatus()
    {
        Assert.That(Types.Where(type => type.IsInterface),
            Is.EqualTo(model == PlatformModel ? new[] { typeof(IHasResponseStatus) } : []));
    }

    [Test]
    public void EveryClassIsSealedNonGenericAndWithoutABaseClass()
    {
        using (Assert.EnterMultipleScope())
        {
            foreach (var type in Classes)
            {
                Assert.That(type.IsSealed, Is.True, $"{type.Name} is sealed");
                Assert.That(type.IsGenericType, Is.False, $"{type.Name} is not generic");
                Assert.That(type.BaseType, Is.EqualTo(typeof(object)), $"{type.Name} has no base class");
                Assert.That(type.GetConstructor(Type.EmptyTypes), Is.Not.Null, $"{type.Name} has a parameterless constructor");
            }
        }
    }

    [Test]
    public void OnlyEnvelopesAndErrorResponseImplementIHasResponseStatus()
    {
        var implementers = Classes.Where(type => type.GetInterfaces().Length > 0).ToList();
        using (Assert.EnterMultipleScope())
        {
            foreach (var type in implementers)
            {
                Assert.That(type.GetInterfaces(), Is.EqualTo(new[] { typeof(IHasResponseStatus) }), type.Name);
                Assert.That(type == typeof(ErrorResponse) || type.Name.EndsWith("ResponseDTO", StringComparison.Ordinal),
                    Is.True, $"{type.Name} is an envelope");
            }

            Assert.That(implementers, Is.Not.Empty, "the assembly declares envelopes");
            Assert.That(implementers.Contains(typeof(ErrorResponse)), Is.EqualTo(model == PlatformModel));
        }
    }

    [Test]
    public void EveryPropertyHasAnAllowedType()
    {
        using (Assert.EnterMultipleScope())
        {
            foreach (var property in Classes.SelectMany(type => type.GetProperties()))
            {
                var allowed = IsAllowed(property.PropertyType)
                              || (property.Name == "Meta" && property.PropertyType == typeof(Dictionary<string, string>));
                Assert.That(allowed, Is.True, $"{property.DeclaringType!.Name}.{property.Name}: {property.PropertyType}");
            }
        }
    }

    [Test]
    public void EveryEnvelopeWrapsItsPayloadAndNamesItsRequest()
    {
        var envelopes = Classes.Where(type => type.Name.EndsWith("ResponseDTO", StringComparison.Ordinal)).ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(envelopes, Is.Not.Empty, "the assembly declares envelopes");
            foreach (var envelope in envelopes)
            {
                var payloadName = envelope.Name[..^"DTO".Length];
                var requestName = payloadName[..^"Response".Length];
                var payload = Types.SingleOrDefault(type => type.Name == payloadName);
                Assert.That(payload, Is.Not.Null, $"{envelope.Name} has the payload {payloadName}");
                Assert.That(Types.Any(type => type.Name == requestName), Is.True, $"{envelope.Name} has the request {requestName}");
                Assert.That(envelope.GetProperties().Select(p => (p.Name, p.PropertyType)), Is.EquivalentTo(new[]
                {
                    ("Result", payload), ("ResponseStatus", typeof(ResponseStatus)),
                }), envelope.Name);
            }
        }
    }

    [Test]
    public void EveryTimestampIsADateTimeOffset()
    {
        Assert.That(Classes.SelectMany(type => type.GetProperties()).Select(p => Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType),
            Has.None.EqualTo(typeof(DateTime)).And.None.EqualTo(typeof(DateOnly)).And.None.EqualTo(typeof(TimeSpan)));
    }

    /// <summary>No enum names its zero, by an alias either, so a value nobody assigned is no member and is never
    /// written as one: the serializer refuses it and a guarded property refuses it at assignment. A zero that is
    /// a value of its set (<c>None</c> of cleared flags, <c>Unknown</c> of an observation) is an exception this
    /// test lists by type and member, with the JSON and the schema it then has.</summary>
    [Test]
    public void EveryZeroIsIntentional()
    {
        var enums = Types.Where(type => type.IsEnum).ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(enums.Select(type => type.Name), model == ServiceModel
                ? Is.EquivalentTo(new[] { "AtrRecordSeverity", "AtrReportKind", "AtrReportVerdict" })
                : Is.Empty, "a new enum is read against the rule and added here");
            foreach (var type in enums)
            {
                var zero = Activator.CreateInstance(type);
                var names = type.GetFields(BindingFlags.Public | BindingFlags.Static)
                    .Where(field => Equals(field.GetValue(null), zero)).Select(field => field.Name).ToArray();
                Assert.That(names, Is.Empty, $"{type.Name}: unexpected zero ({string.Join(", ", names)})");
                Assert.That(Enum.GetValuesAsUnderlyingType(type).Cast<int>(),
                    Is.EqualTo(Enumerable.Range(1, names.Length + Enum.GetNames(type).Length)),
                    $"{type.Name} counts from 1 in its declared order");
            }
        }
    }

    /// <summary>A property that holds one enum value refuses zero and a number that names no member when it is
    /// assigned, which is before a response is written: a refusal while it is written reached a client as a body
    /// that does not parse. An enum in another shape has no such setter and is listed here, with where it is
    /// checked.</summary>
    [Test]
    public void ScalarAssessmentsRefuseZeroAtAssignment()
    {
        var enumProperties = Classes.SelectMany(type => type.GetProperties()).Where(property => HoldsAnEnum(property.PropertyType))
            .ToList();
        var scalars = enumProperties.Where(property => property.PropertyType.IsEnum).ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(scalars.Select(Name), model == ServiceModel
                ? Is.EquivalentTo(new[]
                {
                    "AtrRecord.Severity", "AtrReportDetail.Kind", "AtrReportDetail.Verdict", "AtrReportSummary.Kind",
                    "AtrReportSummary.Verdict",
                })
                : Is.Empty);
            // The request's filter: absent is null, and the handler reads the parameter as a string it validates.
            Assert.That(enumProperties.Except(scalars).Select(Name),
                model == ServiceModel ? Is.EqualTo(new[] { "QueryAtrReportRecords.Severity" }) : Is.Empty,
                "an optional enum or a list of them is checked where the response is built");
            foreach (var property in scalars)
            {
                var type = property.PropertyType;
                var instance = Activator.CreateInstance(property.DeclaringType!);
                foreach (var refused in new[] { 0, -1, Enum.GetNames(type).Length + 1, 99 })
                {
                    Assert.That(() => property.SetValue(instance, Enum.ToObject(type, refused)),
                        Throws.TypeOf<TargetInvocationException>().With.InnerException.TypeOf<ArgumentOutOfRangeException>(),
                        $"{Name(property)} = {refused}");
                }

                foreach (var member in Enum.GetValues(type))
                {
                    property.SetValue(instance, member);
                    Assert.That(property.GetValue(instance), Is.EqualTo(member), Name(property));
                }
            }
        }

        static string Name(PropertyInfo property) => $"{property.DeclaringType!.Name}.{property.Name}";
    }

    private static bool HoldsAnEnum(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsEnum
               || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>)
                                      && HoldsAnEnum(type.GetGenericArguments()[0]));
    }

    private bool IsAllowed(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (ScalarTypes.Contains(type) || (type.IsEnum && ModelAssemblies.Contains(type.Assembly)))
        {
            return true;
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
        {
            return IsAllowed(type.GetGenericArguments()[0]);
        }

        return type.IsClass && ModelAssemblies.Contains(type.Assembly);
    }
}
