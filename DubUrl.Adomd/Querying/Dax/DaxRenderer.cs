using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DubUrl.Adomd.Querying.Dax.Formatters;
using DubUrl.Querying.Dialects.Formatters;
using DubUrl.Querying.Dialects.Renderers;

namespace DubUrl.Adomd.Querying.Dax;

internal class DaxRenderer : IRenderer
{
    protected INullFormatter Null { get; }
    protected BaseValueFormatter Value { get; }
    protected IIdentifierFormatter Identity { get; }

    protected DaxRenderer(BaseValueFormatter value, INullFormatter @null, IIdentifierFormatter identity)
        => (Value, Null, Identity) = (value, @null, identity);

    public DaxRenderer()
        : this(new DaxValueFormatter(), new DaxNullFormatter(), new IdentifierSingleQuotedFormatter()) { }

    public string Render(object? obj, string format)
    {
        if (string.IsNullOrWhiteSpace(format))
            return obj?.ToString() ?? "<empty>";

        if (format.Equals("identity", StringComparison.InvariantCultureIgnoreCase))
            return Identity.Format(obj ?? throw new ArgumentNullException(nameof(obj)));

        if (format.Equals("value", StringComparison.InvariantCultureIgnoreCase))
        {
            if (obj is null || obj == DBNull.Value)
                return Null.Format();
            if (Value.Values.TryGetValue(obj.GetType(), out var formatter))
                return formatter.Format(obj);
            else
                throw new ArgumentException($"No value formatter was found for the type '{obj.GetType().Name}'", nameof(format));
        }
        else
            throw new ArgumentException($"The format '{format}' is not a supported format. Only 'identifty' and 'value' are supported.", nameof(format));
    }
}
