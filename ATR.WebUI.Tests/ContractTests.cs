using System.Reflection;
using ATR.WebUI.ServiceModel.Types;

namespace ATR.WebUI.Tests;

/// <summary>The ServiceModel rules of CLAUDE.md, "API contract", over every public type in the assembly.</summary>
[TestFixture]
[Category("Contract")]
public sealed class ContractTests
{
    private static readonly Assembly ServiceModel = typeof(IHasResponseStatus).Assembly;

    private static readonly Type[] Types = ServiceModel.GetExportedTypes();

    private static IEnumerable<Type> Classes => Types.Where(type => type.IsClass);

    private static readonly HashSet<Type> ScalarTypes =
    [
        typeof(bool), typeof(int), typeof(long), typeof(double), typeof(decimal), typeof(string), typeof(DateTimeOffset),
    ];

    [Test]
    public void TheAssemblyReferencesOnlyTheRuntime()
    {
        Assert.That(ServiceModel.GetReferencedAssemblies().Select(a => a.Name),
            Is.All.Matches<string?>(name => name is not null && name.StartsWith("System", StringComparison.Ordinal)));
    }

    [Test]
    public void TheOnlyInterfaceIsIHasResponseStatus()
    {
        Assert.That(Types.Where(type => type.IsInterface), Is.EqualTo(new[] { typeof(IHasResponseStatus) }));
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

            Assert.That(implementers, Does.Contain(typeof(ErrorResponse)));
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

    private static bool IsAllowed(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (ScalarTypes.Contains(type) || (type.IsEnum && type.Assembly == ServiceModel))
        {
            return true;
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
        {
            return IsAllowed(type.GetGenericArguments()[0]);
        }

        return type.IsClass && type.Assembly == ServiceModel;
    }
}
