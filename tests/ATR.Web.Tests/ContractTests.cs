using System.Reflection;
using ATR.Web.PlatformModel.Types;
using ATR.Web.ServiceModel.Types;

namespace ATR.Web.Tests;

/// <summary>The rules of <c>.claude/rules/contracts.rule.md</c>, over every public type of one model assembly:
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
            }

            Assert.That(implementers, Is.Not.Empty, "the assembly declares envelopes");
            Assert.That(implementers, Is.EquivalentTo(Classes.Where(type => type.Name.EndsWith("Response", StringComparison.Ordinal))),
                "a class is named Response exactly when it carries a ResponseStatus");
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

    /// <summary>The envelope is the request's full name with <c>Response</c> after it, in the request's assembly, so
    /// code that has a request finds the type of its answer and of its error by name alone. A result under that name
    /// would be found in the envelope's place and has no <c>ResponseStatus</c> to carry the error.</summary>
    [Test]
    public void EveryEnvelopeWrapsItsPayloadAndNamesItsRequest()
    {
        var envelopes = Classes.Where(type => type.IsAssignableTo(typeof(IHasResponseStatus)) && type != typeof(ErrorResponse))
            .ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(envelopes, Is.Not.Empty, "the assembly declares envelopes");
            foreach (var envelope in envelopes)
            {
                var requestName = envelope.FullName![..^"Response".Length];
                var result = _assembly.GetType(requestName + "Result");
                Assert.That(result, Is.Not.Null, $"{envelope.Name} has the result {requestName}Result");
                Assert.That(_assembly.GetType(requestName), Is.Not.Null, $"{envelope.Name} has the request {requestName}");
                Assert.That(envelope.GetProperties().Select(p => (p.Name, p.PropertyType)), Is.EquivalentTo(new[]
                {
                    ("Result", result), ("ResponseStatus", typeof(ResponseStatus)),
                }), envelope.Name);
            }
        }
    }

    /// <summary>The fields a client of any version reads an error by: a field added, lost or renamed here is a change
    /// of the contract of every endpoint.</summary>
    [Test]
    public void TheErrorTypesHaveTheseFieldsAndNoOther()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(typeof(ResponseStatus).GetProperties().Select(p => (p.Name, p.PropertyType)), Is.EquivalentTo(new[]
            {
                ("ErrorCode", typeof(string)), ("Message", typeof(string)), ("StackTrace", typeof(string)),
                ("Errors", typeof(List<ResponseError>)), ("Meta", typeof(Dictionary<string, string>)),
            }));
            Assert.That(typeof(ResponseError).GetProperties().Select(p => (p.Name, p.PropertyType)), Is.EquivalentTo(new[]
            {
                ("ErrorCode", typeof(string)), ("FieldName", typeof(string)), ("Message", typeof(string)),
                ("Meta", typeof(Dictionary<string, string>)),
            }));
        }
    }

    [Test]
    public void EveryTimestampIsADateTimeOffset()
    {
        Assert.That(Classes.SelectMany(type => type.GetProperties()).Select(p => Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType),
            Has.None.EqualTo(typeof(DateTime)).And.None.EqualTo(typeof(DateOnly)).And.None.EqualTo(typeof(TimeSpan)));
    }

    /// <summary>No enum names its zero, by an alias either, so a value nobody assigned does not name a member and
    /// is never written as one: the serializer refuses it and a guarded property refuses it at assignment. A zero
    /// that is a value of its set (<c>None</c> of cleared flags, <c>Unknown</c> of an observation) is an exception
    /// this test lists by type and member, with the JSON and the schema it then has.</summary>
    [Test]
    public void EveryZeroIsIntentional()
    {
        var enums = Types.Where(type => type.IsEnum).ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(enums.Select(type => type.Name), model == ServiceModel
                ? Is.EquivalentTo(new[] { "AtrRecordSeverity", "AtrReportKind", "AtrReportVerdict", "AtrSnapshotErrorCode" })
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

    /// <summary>A property that holds one enum value refuses zero and a number that does not name a member when
    /// it is assigned, which is before a response is written. An enum in another shape has no such setter and is
    /// listed here, with where it is checked.</summary>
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
            // The request's filter: absent is null, and the handler reads the parameter as a string it validates. The
            // snapshot's error code: Verdicts alone sets it, to a member it names, and the converter refuses any other
            // value before a byte of the response is sent.
            Assert.That(enumProperties.Except(scalars).Select(Name),
                model == ServiceModel
                    ? Is.EquivalentTo(new[]
                    {
                        "AtrReportDetail.SnapshotErrorCode", "AtrReportSummary.SnapshotErrorCode",
                        "QueryAtrReportRecords.Severity",
                    })
                    : Is.Empty,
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
