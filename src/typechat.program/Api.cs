// Copyright (c) Microsoft. All rights reserved.

using System.Globalization;

namespace Microsoft.TypeChat;

/// <summary>
/// Represents an API.
/// - Type information for the Api.
/// - Ability to call the API in a late bound dynamic fashion
/// </summary>
public class Api
{
    private static readonly object?[] s_emptyArgs = Array.Empty<object?>();

    private readonly ApiTypeInfo _typeInfo;
    private readonly object _apiImpl;

    /// <summary>
    /// Create an Api using ALL Public instance methods of the supplied apiImpl
    /// </summary>
    /// <param name="apiImpl">object that implements t`he API</param>
    public Api(object apiImpl)
        : this(new ApiTypeInfo(apiImpl.GetType()), apiImpl)
    {

    }

    /// <summary>
    /// Create an Api using the supplied methods + type info implemented in the given object instance
    /// </summary>
    /// <param name="typeInfo">Type information for the Api</param>
    /// <param name="apiImpl">object instance that implements the API</param>
    public Api(ApiTypeInfo typeInfo, object apiImpl)
    {
        ArgumentVerify.ThrowIfNull(typeInfo, nameof(typeInfo));
        ArgumentVerify.ThrowIfNull(apiImpl, nameof(apiImpl));
        _typeInfo = typeInfo;
        _apiImpl = apiImpl;
    }

    /// <summary>
    /// Type information for this Api
    /// </summary>
    public ApiTypeInfo TypeInfo => _typeInfo;

    /// <summary>Read-only JSON binding options shared by interpreted and compiled program calls.</summary>
    public static JsonSerializerOptions ArgumentOptions => JsonProgramConvertor.ArgumentOptions;

    /// <summary>
    /// The object that implements the Api
    /// </summary>
    public object Implementation => _apiImpl;

    /// <summary>
    /// Diagnostics
    /// </summary>
    public event Action<string, dynamic[], dynamic> CallCompleted;

    /// <summary>
    /// Call a method with name using the given args
    /// A ProgramInterpreter can use this method to call APIs
    /// </summary>
    /// <param name="name">method name</param>
    /// <param name="args">arguments for method</param>
    /// <returns>Result, if any</returns>
    public dynamic Call(string name, params dynamic[] args)
    {
        var method = BindMethod(name, args);
        dynamic[] callArgs = CreateCallArgs(name, args, method.Params);
        dynamic retVal = method.Method.Invoke(_apiImpl, callArgs);
        NotifyCall(name, args, retVal);
        return retVal;
    }

    /// <summary>
    /// Call a method with name using the given args
    /// A ProgramInterpreter can use this method to call APIs
    /// </summary>
    /// <param name="name">method name</param>
    /// <param name="args">args</param>
    /// <returns>Result, if any</returns>
    public async Task<dynamic> CallAsync(string name, params dynamic[] args)
    {
        ApiMethod method = BindMethod(name, args);
        if (!method.ReturnType.IsAsync())
        {
            return Call(name, args);
        }

        dynamic[] callArgs = CreateCallArgs(name, args, method.Params);
        var task = (Task)method.Method.Invoke(_apiImpl, callArgs);
        object? result = null;
        if (method.Method.ReturnType.IsGenericType)
        {
            result = await (dynamic)task;
        }
        else
        {
            await task.ConfigureAwait(false);
        }
        NotifyCall(name, args, result);
        return result;
    }

    private dynamic[] CreateCallArgs(string name, dynamic[] jsonArgs, ParameterInfo[] paramsInfo)
    {
        if (jsonArgs.Length != paramsInfo.Length)
        {
            ProgramException.ThrowArgCountMismatch(name, jsonArgs.Length, paramsInfo.Length);
        }
        if (paramsInfo.Length == 0)
        {
            return s_emptyArgs;
        }
        ConvertObjects(jsonArgs, paramsInfo);
        return jsonArgs;
    }

    /// <summary>
    /// Dynamically type cast/convert args to the expected type
    /// </summary>
    private dynamic[] ConvertObjects(dynamic[] jsonArgs, ParameterInfo[] paramsInfo)
    {
        for (int i = 0; i < jsonArgs.Length; ++i)
        {
            jsonArgs[i] = jsonArgs[i] is JsonNode node
                ? BindArgument(paramsInfo[i], node)
                : ConvertObject(jsonArgs[i], paramsInfo[i].ParameterType);
        }
        return jsonArgs;
    }

    private dynamic[] ConvertObjects(dynamic[] jsonArgs, Type expectedType)
    {
        for (int i = 0; i < jsonArgs.Length; ++i)
        {
            jsonArgs[i] = ConvertObject(jsonArgs[i], expectedType);
        }
        return jsonArgs;
    }

    private dynamic ConvertObject(dynamic arg, Type expectedType)
    {
        if (arg is null || arg is JsonNode)
        {
            return BindResult(expectedType, (object?)arg);
        }
        if (expectedType.IsInstanceOfType((object)arg))
        {
            return arg;
        }
        Type argType = arg.GetType();
        if (expectedType.IsArray != argType.IsArray)
        {
            // Won't try to convert arrays to scalars and vice versa. Let Reflection throw an error
            return arg;
        }
        if (!expectedType.IsArray)
        {
            // Convert plain old scalar if we need to
            return Convert.ChangeType(arg, expectedType);
        }

        return ConvertArray(arg as Array, expectedType.GetElementType());
    }

    private Array ConvertArray(Array array, Type expectedType)
    {
        Array convertedArray = Array.CreateInstance(expectedType, array.Length);
        for (int i = 0; i < array.Length; ++i)
        {
            dynamic value = ConvertObject(array.GetValue(i), expectedType);
            convertedArray.SetValue(value, i);
        }
        return convertedArray;
    }

    /// <summary>
    /// Bind an evaluated argument using the receiving parameter's annotations,
    /// including nullable dictionary values. Mixed collections supply their
    /// evaluated elements as an object array.
    /// </summary>
    public static object? BindArgument(ParameterInfo parameter, object? value)
    {
        ArgumentVerify.ThrowIfNull(parameter, nameof(parameter));
        Type type = parameter.ParameterType;
        bool assignable = type.IsInstanceOfType(value);
        if (assignable && (type.IsFreeFormJson() || !ArgumentLiteralValidator.IsKnownContainer(value)))
        {
            return value;
        }
        if (!assignable && value is not (null or JsonNode or object[]))
        {
            return BindResult(type, value);
        }
        var input = new TypeUseContext().Parameter(parameter);
        if (!assignable && value is JsonNode node)
        {
            value = ArgumentLiteralValidator.Deserialize(node, type, input, parameter.Name);
        }
        ArgumentLiteralValidator.CheckResult(parameter, input, value);
        return value is object[] items && !type.IsInstanceOfType(items)
            ? BindCollection(type, items, input, parameter.Name)
            : value;
    }

    /// <summary>
    /// Bind a nested call or step result to a program parameter without coercing
    /// strings or narrowing numbers. Assignable objects retain their identity.
    /// </summary>
    public static object? BindResult(Type targetType, object? value)
    {
        ArgumentVerify.ThrowIfNull(targetType, nameof(targetType));
        return BindResult(targetType, value, new TypeUse(targetType), targetType.Name);
    }

    private static object? BindResult(Type targetType, object? value, TypeUse input, string path)
    {
        if (value is null && targetType.IsValueType && !targetType.IsNullableValueType())
        {
            throw new ProgramException(ProgramException.ErrorCode.TypeMismatch, $"Expected {targetType.Name}, got null.");
        }
        if (value is null || targetType.IsInstanceOfType(value))
        {
            return value;
        }
        if (value is JsonNode node)
        {
            return ArgumentLiteralValidator.Deserialize(node, targetType, input, path);
        }
        if (targetType.CanWidenFrom(value.GetType()))
        {
            return Convert.ChangeType(value, targetType.GetNullableValueType() ?? targetType, CultureInfo.InvariantCulture);
        }
        throw new ProgramException(ProgramException.ErrorCode.TypeMismatch,
            $"Expected {targetType.Name}, got {value.GetType().Name}.");
    }

    /// <summary>
    /// Bind a program collection containing evaluated calls or references. Used by
    /// the interpreter, expression compiler and generated C#.
    /// </summary>
    public static object BindCollection(Type collectionType, object?[] items)
    {
        ArgumentVerify.ThrowIfNull(collectionType, nameof(collectionType));
        ArgumentVerify.ThrowIfNull(items, nameof(items));
        return BindCollection(collectionType, items, new TypeUse(collectionType), collectionType.Name);
    }

    private static object BindCollection(Type collectionType, object?[] items, TypeUse input, string path)
    {
        if (!collectionType.IsArrayLike(out Type element) || collectionType.IsJsonDom() ||
            (collectionType.IsArray && collectionType.GetArrayRank() != 1))
        {
            throw new ArgumentException($"Expected an array or collection type, got {collectionType}.", nameof(collectionType));
        }

        var item = input.Element(element);
        bool numeric = item.Type.IsNumber() && !item.Type.IsEnum;
        Array values = Array.CreateInstance(element, items.Length);
        for (int i = 0; i < items.Length; i++)
        {
            object? value = items[i];
            if (value is not null && !element.IsInstanceOfType(value))
            {
                string itemPath = $"{path}[{i}]";
                if (value is object[] nested && !element.IsJsonDom() && element.IsArrayLike(out _))
                {
                    value = BindCollection(element, nested, item, itemPath);
                }
                else
                {
                    // Widen numbers directly: serializing a float first can change its double value.
                    if (value is not JsonNode && (!numeric || !value.GetType().IsNumber()))
                    {
                        value = JsonNodeEx.ToJsonNode(value);
                    }
                    value = BindResult(element, value, item, itemPath);
                }
            }
            // A converter can return null even for a non-null input. The type-only
            // overload has no reference annotations for nulls supplied directly.
            if (value is null && !item.IsNullable && (element.IsValueType || items[i] is not null))
            {
                throw ArgumentLiteralValidator.InvalidNull($"{path}[{i}]");
            }
            values.SetValue(value, i);
        }
        var factory = CollectionFactory(collectionType, element) ??
            throw new NotSupportedException($"Cannot construct {collectionType} from program results.");
        return factory(values);
    }

    // Preflight may select a factory but must not invoke application code.
    internal static Func<Array, object>? CollectionFactory(Type collectionType, Type element)
    {
        if (collectionType.IsArray)
        {
            return collectionType.GetArrayRank() == 1 ? values => values : null;
        }
        if (collectionType.IsInterface)
        {
            Type list = typeof(List<>).MakeGenericType(element);
            Type set = typeof(HashSet<>).MakeGenericType(element);
            if (collectionType.IsAssignableFrom(list))
            {
                collectionType = list;
            }
            else if (collectionType.IsAssignableFrom(set))
            {
                collectionType = set;
            }
        }
        if (collectionType.IsAbstract || collectionType.IsArraySegment())
        {
            return null;
        }
        Type enumerable = typeof(IEnumerable<>).MakeGenericType(element);
        if (collectionType.GetConstructor([enumerable]) is { } constructor)
        {
            return values => constructor.Invoke([values]);
        }
        Type collection = typeof(ICollection<>).MakeGenericType(element);
        if (collection.IsAssignableFrom(collectionType) && ArgumentOptions.GetTypeInfo(collectionType).CreateObject is { } create)
        {
            var add = collection.GetMethod(nameof(ICollection<object>.Add));
            return values =>
            {
                object result = create();
                foreach (var value in values)
                {
                    add.Invoke(result, [value]);
                }
                return result;
            };
        }
        var wrapper = collectionType.GetConstructor([typeof(IList<>).MakeGenericType(element)]) ??
            collectionType.GetConstructor([typeof(System.Collections.ICollection)]);
        return wrapper is null ? null : values => wrapper.Invoke([values]);
    }

    private void NotifyCall(string name, dynamic[] args, dynamic result)
    {
        if (CallCompleted is not null)
        {
            try
            {
                CallCompleted(name, args, result);
            }
            catch { }
        }
    }

    protected virtual ApiMethod BindMethod(string name, dynamic[] args)
    {
        return _typeInfo[name];
    }

}

public class Api<T> : Api
{
    public Api(object apiImpl)
        : base(new ApiTypeInfo(typeof(T)), apiImpl)
    {
    }

    public Type Type => typeof(T);

    public TypeSchema GenerateSchema()
    {
        return TypescriptExporter.GenerateAPI(Type);
    }

    public static implicit operator Api<T>(T apiImpl)
    {
        return new Api<T>(apiImpl);
    }
}
