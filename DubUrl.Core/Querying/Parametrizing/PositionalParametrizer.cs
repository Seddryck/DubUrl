using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using DubUrl.Querying.Templating;

namespace DubUrl.Querying.Parametrizing;

public class PositionalParametrizer : IParametrizer
{
    public virtual string GetPlaceholder(int position) => "?";

    public virtual IDbDataParameter CreateTemplateParameter(IDbCommand command, DubUrlParameter parameter)
    {
        // QueryModel callers can supply typed parameters directly. Preserve the
        // distinction between an omitted size and zero just as template rendering does.
        var binding = parameter is TemplateBinding ? parameter
            : new TemplateBinding(parameter.Name, parameter) { Direction = parameter.Direction };
        return CreateParameter(command, binding);
    }

    public virtual void ConfigureTemplateCommand(IDbCommand command) { }

    public PositionalParametrizer()
    { }

    public virtual IDbDataParameter CreateParameter(IDbCommand command, DubUrlParameter parameter)
    {
        var param = command.CreateParameter();
        
        param.Direction = parameter.Direction;
        (param.Precision, param.Scale) = GetPrecision(parameter as IParameterPrecisionable);
        // Some drivers treat zero as an explicit limit. Leave omitted template sizes driver-inferred.
        var size = GetSize(parameter as IParameterSizable);
        if (size.HasValue || parameter is not TemplateBinding)
            param.Size = size.GetValueOrDefault();
        param.DbType = (parameter as TemplateBinding)?.DbType ?? GetDbType(parameter.GetType())
            ?? throw new ArgumentException($"Parameter '{parameter.Name}' is of type '{parameter.GetType().Name}' but this type is not associated with an attribute of type '{nameof(TypeMappingAttribute)}'"); ;

        param.Value = GetValue(parameter.Value);
        return param;
    }

    protected virtual (byte precision, byte scale) GetPrecision(IParameterPrecisionable? precisionable)
        => (precisionable?.Precision ?? default, precisionable?.Scale ?? default);

    protected virtual int? GetSize(IParameterSizable? sizable)
        => sizable is TemplateBinding template ? template.SpecifiedSize : sizable?.Size;

    protected virtual DbType? GetDbType(Type paramType)
        => paramType.GetCustomAttribute<TypeMappingAttribute>()?.DbType;

    protected virtual object GetValue(object? value)
        => value ?? DBNull.Value;
}
