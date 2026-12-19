using System.Reflection;

namespace Mohr.Jonas.ObjMpr;

internal sealed class CommonMemberInfo
{
    private readonly Action<object, object?> _valueSetter;
    private readonly Func<object, object?> _valueGetter;

    public string Name { init; get; }
    public MemberInfo Member { init; get; }
    public Type ValueType { init; get; }
    public bool CanRead { init; get; }
    public bool CanWrite { init; get; }

    public CommonMemberInfo(PropertyInfo propertyInfo)
    {
        _valueSetter = (target, value) => propertyInfo.SetValue(target, value);
        _valueGetter = target => propertyInfo.GetValue(target);
        Name = propertyInfo.Name;
        Member = propertyInfo;
        ValueType = propertyInfo.PropertyType;
        CanRead = propertyInfo.GetMethod?.IsPublic == true;
        CanWrite = IsWritable(propertyInfo);
    }

    public CommonMemberInfo(FieldInfo propertyInfo)
    {
        _valueSetter = (target, value) => propertyInfo.SetValue(target, value);
        _valueGetter = target => propertyInfo.GetValue(target);
        Name = propertyInfo.Name;
        Member = propertyInfo;
        ValueType = propertyInfo.FieldType;
        CanRead = true;
        CanWrite = IsWritable(propertyInfo);
    }

    public static bool IsWritable(MemberInfo member) => member switch
    {
        PropertyInfo property => property.SetMethod?.IsPublic == true,
        FieldInfo field => !field.IsInitOnly,
        _ => false
    };

    public void SetValue(object target, object? value) => _valueSetter(target, value);

    public object? GetValue(object target) => _valueGetter(target);
}
