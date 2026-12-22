using DubUrl.Querying.Parametrizing;
using System.Data;
using System.Runtime.CompilerServices;

namespace DubUrl.Querying;

internal static class OutputParameterBindings
{
    private static readonly ConditionalWeakTable<IDbCommand, List<(DubUrlParameter Parameter, IDbDataParameter Bound)>> Bindings = new();

    internal static void Register(IDbCommand command, DubUrlParameter parameter, IDbDataParameter bound)
    {
        if (parameter.Direction != ParameterDirection.Input)
            Bindings.GetOrCreateValue(command).Add((parameter, bound));
    }

    internal static void Capture(IDbCommand command)
    {
        if (!Bindings.TryGetValue(command, out var bindings)) return;
        foreach (var (parameter, bound) in bindings)
            parameter.SetOutputValue(bound.Value);
    }
}
