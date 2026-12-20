using System.Reflection;
using DubUrl.Querying;
using DubUrl.Querying.Templating;
using NUnit.Framework;

namespace DubUrl.Testing;

internal static class TypedTemplateApiAssertions
{
    public static void HasTypedOverloads(Type type)
    {
        var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance);
        var queries = methods.Where(m => m.GetParameters().FirstOrDefault()?.ParameterType == typeof(ICommandProvider));
        foreach (var method in queries)
        {
            var arity = method.GetGenericArguments().Length;
            Assert.That(methods.Any(candidate => candidate.Name == method.Name
                && candidate.GetGenericArguments().Length == arity + 1
                && candidate.GetParameters().FirstOrDefault()?.ParameterType.IsGenericType == true
                && candidate.GetParameters()[0].ParameterType.GetGenericTypeDefinition() == typeof(TypedCommandTemplate<>)),
                Is.True, $"Missing typed overload for {type.Name}.{method}");
        }
    }
}
