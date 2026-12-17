using System.Text.Json;
using System.Text.Json.Serialization;

namespace ATR.Web.Eye.Configure;

internal static class Json
{
    /// <summary>
    /// camelCase, nulls omitted, enums as camelCase strings and numbers strict. OpenAPI reads the same options, so a
    /// lenient number setting would emit <c>integer|string</c> for every <c>int</c>.
    /// </summary>
    public static WebApplicationBuilder AddJson(this WebApplicationBuilder builder)
    {
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            var serializer = options.SerializerOptions;
            serializer.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            serializer.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
            serializer.NumberHandling = JsonNumberHandling.Strict;
            serializer.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        });
        return builder;
    }
}
