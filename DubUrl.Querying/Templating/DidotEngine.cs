using DubUrl.Querying.Dialects;
using DubUrl.Querying.Dialects.Formatters;
using DubUrl.Querying.Dialects.Renderers;
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel.Design;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Didot.Core.TemplateEngines;
using Didot.Core;
using System.Reflection;

namespace DubUrl.Querying.Templating;

internal class DidotEngine
{
    private readonly string _extension;

    public DidotEngine(string extension)
        => _extension = extension;

    private ITemplateEngine CreateEngine()
    {
        var factory = new TemplateEngineFactory();
        factory.AddOrReplace(".st", Engine => Engine.UseStringTemplate(opt => opt.WithDollarDelimitedExpressions()));
        factory.AddOrReplace(".scriban", Engine => Engine.UseScriban());
        factory.AddOrReplace(".hdb", Engine => Engine.UseHandlebars());
        factory.AddOrReplace(".mustache", Engine => Engine.UseMorestachio());
        factory.AddOrReplace(".liquid", Engine => Engine.UseFluid());
        factory.Configure(config => config.WithoutWrapAsModel());
        return factory.Create(_extension);
    }

    public DidotRenderer Prepare(string source)
        => new (CreateEngine().Prepare(source));

    public DidotRenderer Prepare(string source, IDictionary<string, string>? subTemplates = null, IDictionary<string, IDictionary<string, object?>>? @dictionaries = null, IDialect? dialect = null, Func<object?, string>? parameter = null)
    {
        // Formatters and mappings belong to the prepared template.
        var engine = CreateEngine();
        // StringTemplate catches formatter exceptions. Preserve binding and identifier failures so
        // callers cannot accidentally execute partially rendered SQL.
        var failure = new AsyncLocal<Exception?>();
        ConfigureBindingFormatters(engine, dialect, parameter, failure);
        ConfigureDialectFormatters(engine, dialect, failure);
        if (subTemplates is not null)
            foreach (var subTemplate in subTemplates)
                engine.AddFunction(subTemplate.Key, () => subTemplate.Value);
        if (@dictionaries is not null)
            foreach (var @dictionary in @dictionaries)
                engine.AddMappings(@dictionary.Key, @dictionary.Value.ToDictionary(kvp => kvp.Key, kvp => kvp.Value ?? string.Empty));
        return new DidotRenderer(engine.Prepare(source), failure);
    }

    private static void ConfigureBindingFormatters(ITemplateEngine engine, IDialect? dialect,
        Func<object?, string>? parameter, AsyncLocal<Exception?> failure)
    {
        string CheckedBinding(Func<string> render)
        {
            try { return render(); }
            catch (Exception exception)
            {
                failure.Value ??= exception;
                return string.Empty;
            }
        }

        Func<object?, string> bind = parameter ??
            (_ => throw new InvalidOperationException("Use RenderCommand to render bound parameters."));
        engine.AddFormatter("parameter", (object? input) => CheckedBinding(() =>
        {
            if (input is AbsentTemplateInput absent) absent.Throw();
            return bind(input);
        }));
        engine.AddFormatter("predicate", (object? input) => CheckedBinding(() =>
        {
            if (input is AbsentTemplateInput absent) absent.Throw();
            if (input is not SqlPredicate predicate)
                throw new ArgumentException("The predicate format requires a SqlPredicate.");
            if (dialect is null)
                throw new InvalidOperationException("Rendering a predicate requires a SQL dialect.");
            if (parameter is null)
                throw new InvalidOperationException("Use RenderCommand to render SQL predicates.");
            return $"({dialect.RenderPredicate(new SqlPredicateContext(dialect, predicate, bind))})";
        }));
    }

    private static void ConfigureDialectFormatters(ITemplateEngine engine, IDialect? dialect,
        AsyncLocal<Exception?> failure)
    {
        if (dialect?.Renderer is { } renderer)
        {
            string RenderChecked(object? input, string format)
            {
                if (input is AbsentTemplateInput absent)
                {
                    try { absent.Throw(); }
                    catch (ArgumentException exception) { failure.Value ??= exception; }
                    return string.Empty;
                }
                try
                {
                    return renderer.Render(input, format);
                }
                catch (InvalidIdentifierException exception)
                {
                    failure.Value ??= exception;
                    return string.Empty;
                }
            }
            engine.AddFormatter("value", (object? input) => RenderChecked(input, "value"));
            engine.AddFormatter("identity", (object? input) => RenderChecked(input, "identity"));
        }
    }
}
