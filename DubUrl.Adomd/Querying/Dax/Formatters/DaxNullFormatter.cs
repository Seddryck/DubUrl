using DubUrl.Querying.Dialects.Formatters;

namespace DubUrl.Adomd.Querying.Dax.Formatters;

internal class DaxNullFormatter : INullFormatter
{
    public string Format()
        => "BLANK()";
}
