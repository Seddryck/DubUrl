using System.Data;
using System.Dynamic;

namespace DubUrl.Querying;

internal static class DataReaderExtensions
{
    /// <summary>
    ///     An IDataReader extension method that converts the @this to an expando object.
    /// </summary>
    /// <param name="this">The @this to act on.</param>
    /// <returns>@this as a dynamic.</returns>
    public static dynamic ToExpandoObject(this IDataReader @this)
    {
        var entity = new ExpandoObject();
        for (int i = 0; i < @this.FieldCount; i++)
            entity.TryAdd(@this.GetName(i), @this.GetValue(i));

        return entity;
    }
}
