using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace ATR.Web.Platform.Configure;

public static class Json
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
