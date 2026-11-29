using DubUrl.Querying.Dialects.Casters;
using DubUrl.Querying.Dialects.Functions;
using DubUrl.Querying.Dialects.Renderers;
using DubUrl.Querying.TypeMapping;
using DubUrl.Querying.Templating;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DubUrl.Querying.Dialects;

public interface IDialect
{
    public IRenderer Renderer { get; }
    public ICaster[] Casters { get; }

    string[] Aliases { get; }
    ILanguage Language { get; }
    IDbTypeMapper DbTypeMapper { get; }
    ISqlFunctionMapper SqlFunctionMapper { get; }
    DialectCapabilities Capabilities { get; }

    /// <summary>Renders a SQL template predicate with the connector's parameter binding.</summary>
    string RenderPredicate(SqlPredicateContext context) => throw context.Unsupported();

    /// <summary>Renders queries that operate on a table or view.</summary>
    TableSqlRenderer TableSqlRenderer => TableSqlRenderer.Default;

    /// <summary>Validates the supplied qualifiers and renders a table name for SQL queries.</summary>
    string RenderTableName(SchemaSqlObjectName table)
        => StandardSchemaSqlRenderer.RenderDefaultTableName(this, table);

    /// <summary>SQL syntax used by schema generation; override for provider-specific operations.</summary>
    ISchemaSqlRenderer SchemaSqlRenderer => StandardSchemaSqlRenderer.Instance;
}
