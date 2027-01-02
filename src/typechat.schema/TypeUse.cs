// Copyright (c) Microsoft. All rights reserved.

using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
#if NET6_0_OR_GREATER
using System.Diagnostics.CodeAnalysis;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
#endif

namespace Microsoft.TypeChat.Schema;

// Share the declared input types between schema generation and program validation.
internal sealed class TypeUseContext
{
#if NET6_0_OR_GREATER
    private readonly NullabilityInfoContext _context = new();

    public NullabilityInfo GetNullability(MemberInfo member, JsonPropertyInfo? input) =>
        input?.AssociatedParameter?.AttributeProvider is ParameterInfo parameter
            ? _context.Create(parameter)
            : member is PropertyInfo property ? _context.Create(property) : _context.Create((FieldInfo)member);
#endif

    public TypeUse Member(TypeUse owner, MemberInfo member, Type type, JsonPropertyInfo? input, bool read = false)
    {
#if NET6_0_OR_GREATER
        var info = GetNullability(member, input);
        return owner.BindMember(member, input?.AssociatedParameter?.AttributeProvider as ParameterInfo, info, read);
#else
        return new TypeUse(type);
#endif
    }

    public TypeUse Parameter(ParameterInfo parameter)
    {
#if NET6_0_OR_GREATER
        var info = _context.Create(parameter);
        if (parameter.Position == -1 && info.Type.IsTask() && info.GenericTypeArguments.Length == 1)
        {
            info = info.GenericTypeArguments[0];
        }
        return new TypeUse(info, read: parameter.Position == -1);
#else
        return new TypeUse(parameter.ParameterType);
#endif
    }
}

// The same CLR type can have different nullability at each use, including inside collections.
internal readonly struct TypeUse
{
    public Type Type { get; }
    public bool IsNullable { get; }

    public bool AllowsNull(MemberInfo member) => IsNullable && !member.IsDefined(typeof(RequiredAttribute));

    // A boxed JsonElement or a JsonValue wrapping a null document is non-null
    // in the CLR but still writes the JSON null token.
    public bool CanWriteNullToken => Type == typeof(JsonElement) || Type == typeof(JsonValue) ||
        Type == typeof(JsonNode) || Type == typeof(object);

    public bool AllowsJsonNull(bool result) => IsNullable || (result && CanWriteNullToken);

    // Extension data in JsonObject and JsonElement bags can hold a JSON null
    // token. An object dictionary stores a CLR null and needs a nullable value.
    public bool AllowsExtensionNull => Type.IsJsonDom() ||
        (Type.IsDictionary(out _, out var value) && (value == typeof(JsonElement) || Element(value).IsNullable));

    public TypeUse(Type type)
    {
        Type = type.GetNullableValueType() ?? type;
        IsNullable = Type != type;
    }

    // The outer nullability belongs at the use site. Only annotations inside
    // the type arguments can change the declaration itself.
    public bool SameArguments(TypeUse other)
    {
        if (Type != other.Type)
        {
            return false;
        }
#if NET6_0_OR_GREATER
        int count = _arguments?.Length ?? 0;
        if (count != (other._arguments?.Length ?? 0))
        {
            return false;
        }
        for (int i = 0; i < count; i++)
        {
            if (_arguments[i].IsNullable != other._arguments[i].IsNullable ||
                !_arguments[i].SameArguments(other._arguments[i]))
            {
                return false;
            }
        }
#endif
        return true;
    }

    public TypeUse Base(Type parent)
    {
#if NET6_0_OR_GREATER
        Type definition = Type.IsGenericType ? Type.GetGenericTypeDefinition() : Type;
        int index = 0;
        return new TypeUse(parent, definition.BaseType, _arguments, NullableFlags(definition.CustomAttributes), ref index);
#else
        return new TypeUse(parent);
#endif
    }

    public TypeUse Element(Type elementType)
    {
#if NET6_0_OR_GREATER
        if (Type.IsArray)
        {
            return _arguments is { Length: 1 } ? _arguments[0] : new TypeUse(elementType);
        }
        var contract = Type.CollectionInterface();
        if (contract is not null && contract.GetGenericArguments()[^1] == elementType)
        {
            // Follow the actual base declarations before projecting onto IEnumerable<T>
            // or the dictionary interface. Each declaration can add ? or reorder arguments.
            var use = this;
            while (use.Type != contract)
            {
                Type definition = use.Type.IsGenericType ? use.Type.GetGenericTypeDefinition() : use.Type;
                int index = 0;
                if (use.Type.BaseType is { } parent && parent.GetInterfaces().Contains(contract))
                {
                    use = use.Base(parent);
                }
                else
                {
                    var shape = definition.CollectionInterface();
                    var next = contract;
                    // GetInterfaces flattens the hierarchy. Walk the most specific link
                    // first so each declaration can contribute its own annotations.
                    foreach (var candidate in definition.GetInterfaces())
                    {
                        if (candidate.GetInterfaces().Contains(shape))
                        {
                            shape = candidate;
                            next = candidate.ContainsGenericParameters
                                ? use.Type.GetInterfaces().First(i => i.IsGenericType &&
                                    i.GetGenericTypeDefinition() == candidate.GetGenericTypeDefinition() &&
                                    i.GetInterfaces().Contains(next))
                                : candidate;
                        }
                    }
                    use = new TypeUse(next, shape, use._arguments, InterfaceFlags(definition, shape), ref index);
                }
            }
            if (use._arguments is { Length: > 0 })
            {
                return use._arguments[^1];
            }
        }
#endif
        return new TypeUse(elementType);
    }

#if NET6_0_OR_GREATER
    private readonly TypeUse[]? _arguments;

    public TypeUse(NullabilityInfo info, bool read = false) : this(info.Type)
    {
        var state = read || info.WriteState == NullabilityState.Unknown ? info.ReadState : info.WriteState;
        if (state != NullabilityState.Unknown)
        {
            IsNullable = state == NullabilityState.Nullable;
        }
        _arguments = info.ElementType is { } element
            ? [new TypeUse(element, read)]
            : Array.ConvertAll(info.GenericTypeArguments, argument => new TypeUse(argument, read));
    }

    private TypeUse(Type type, Type shape, TypeUse[]? supplied, byte[] flags, ref int index) : this(type)
    {
        // NullableAttribute encodes the open type in preorder. Concrete non-generic
        // value types have no slot, but generic parameters (even struct-constrained ones) do.
        shape = Nullable.GetUnderlyingType(shape) ?? shape;
        if (shape.IsGenericParameter || shape.IsGenericType || !shape.IsValueType)
        {
            byte flag = flags.Length == 1 ? flags[0] : flags.ElementAtOrDefault(index);
            index++;
            IsNullable |= flag == 2 && !type.IsValueType;
        }
        if (shape.IsGenericParameter)
        {
            if (supplied is not null && shape.GenericParameterPosition < supplied.Length)
            {
                var argument = supplied[shape.GenericParameterPosition];
                IsNullable |= argument.IsNullable;
                _arguments = argument._arguments;
            }
        }
        else if (shape.IsArray)
        {
            _arguments = [new TypeUse(Type.GetElementType(), shape.GetElementType(), supplied, flags, ref index)];
        }
        else if (shape.IsGenericType)
        {
            Type[] parameters = shape.GetGenericArguments();
            Type[] types = Type.GetGenericArguments();
            _arguments = new TypeUse[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                _arguments[i] = new TypeUse(types[i], parameters[i], supplied, flags, ref index);
            }
        }
    }

    private TypeUse(TypeUse bound, bool nullable)
    {
        Type = bound.Type;
        IsNullable = nullable;
        _arguments = bound._arguments;
    }

    public TypeUse BindMember(MemberInfo member, ParameterInfo? parameter, NullabilityInfo info, bool read)
    {
        var reflected = new TypeUse(info, read);
        MemberInfo source = parameter?.Member ?? member;
        if (source.DeclaringType is not { IsConstructedGenericType: true } declaring)
        {
            return reflected;
        }
        var owner = this;
        while (owner.Type != declaring && owner.Type.BaseType is { } parent)
        {
            owner = owner.Base(parent);
        }
        if (owner.Type != declaring || owner._arguments is not { Length: > 0 })
        {
            return reflected;
        }

        // Reflection on Box<string>.Value cannot tell whether the caller supplied
        // string or string?. Substitute the open member's T, retaining its own T?.
        var definition = declaring.GetGenericTypeDefinition().GetMemberWithSameMetadataDefinitionAs(source);
        Type shape = definition switch
        {
            PropertyInfo property => property.PropertyType,
            FieldInfo field => field.FieldType,
            ConstructorInfo ctor => ctor.GetParameters()[parameter.Position].ParameterType,
            _ => throw new SchemaException($"Unsupported generic member {source}.")
        };
        if (!shape.ContainsGenericParameters)
        {
            return reflected;
        }
        var flags = NullableFlags(parameter?.CustomAttributes ?? member.CustomAttributes);
        for (MemberInfo? scope = source; flags.Length == 0 && scope is not null; scope = scope.DeclaringType)
        {
            var context = scope.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName == typeof(NullableContextAttribute).FullName);
            if (context?.ConstructorArguments[0].Value is byte flag)
            {
                flags = [flag];
            }
        }
        int index = 0;
        var bound = new TypeUse(info.Type, shape, owner._arguments, flags, ref index);
        // A constructor parameter supplies its own contract. Otherwise flow
        // attributes can be on the property or its getter/setter parameter.
        var attributes = parameter?.CustomAttributes ?? member.CustomAttributes;
        if (parameter is null && member is PropertyInfo propertyInfo)
        {
            var accessor = read ? propertyInfo.GetMethod?.ReturnParameter : propertyInfo.SetMethod?.GetParameters().Last();
            if (accessor is not null)
            {
                attributes = attributes.Concat(accessor.CustomAttributes);
            }
        }
        if (attributes.Any(a => a.AttributeType == (read ? typeof(NotNullAttribute) : typeof(DisallowNullAttribute))))
        {
            return new TypeUse(bound, false);
        }
        if (attributes.Any(a => a.AttributeType == (read ? typeof(MaybeNullAttribute) : typeof(AllowNullAttribute))))
        {
            return new TypeUse(bound, !info.Type.IsValueType || info.Type.IsNullableValueType());
        }
        return shape.IsGenericParameter ? bound : new TypeUse(bound, reflected.IsNullable);
    }

    private static byte[] NullableFlags(IEnumerable<CustomAttributeData> attributes)
    {
        // Older target frameworks embed their own copy of NullableAttribute.
        var attribute = attributes.FirstOrDefault(a => a.AttributeType.FullName == typeof(NullableAttribute).FullName);
        return attribute?.ConstructorArguments[0].Value switch
        {
            byte flag => [flag],
            IEnumerable<CustomAttributeTypedArgument> flags => flags.Select(f => (byte)f.Value).ToArray(),
            _ => []
        };
    }

    // Cache open declarations, not use-site nullability or closed types. Weak keys
    // let a collectible definition and all its metadata go away together.
    private static readonly ConditionalWeakTable<Type, Dictionary<Type, byte[]>> s_interfaceFlags = new();

    private static byte[] InterfaceFlags(Type definition, Type contract)
    {
        // Publish only successful reads. A transient file error must not poison later exports.
        var declarations = s_interfaceFlags.GetValue(definition, ReadInterfaceFlags);
        return declarations.TryGetValue(contract, out var flags) ? flags : [];
    }

    private static Dictionary<Type, byte[]> ReadInterfaceFlags(Type definition)
    {
        // Reflection exposes the interface type, but its annotations live on the
        // InterfaceImpl metadata row. Retain reflected argument bindings without a file.
        var module = definition.Module;
        if (definition.Assembly == typeof(object).Assembly || definition.Assembly.IsDynamic ||
            string.IsNullOrEmpty(definition.Assembly.Location))
        {
            return [];
        }
        using var pe = new PEReader(File.OpenRead(module.FullyQualifiedName));
        var reader = pe.GetMetadataReader();
        if (reader.GetGuid(reader.GetModuleDefinition().Mvid) != module.ModuleVersionId)
        {
            throw new SchemaException($"The module containing {definition} changed after it was loaded.");
        }
        var type = reader.GetTypeDefinition((TypeDefinitionHandle)MetadataTokens.EntityHandle(definition.MetadataToken));
        var declarations = new Dictionary<Type, byte[]>();
        foreach (var handle in type.GetInterfaceImplementations())
        {
            var implementation = reader.GetInterfaceImplementation(handle);
            foreach (var attributeHandle in implementation.GetCustomAttributes())
            {
                var attribute = reader.GetCustomAttribute(attributeHandle);
                var constructor = module.ResolveMethod(MetadataTokens.GetToken(attribute.Constructor));
                if (constructor.DeclaringType?.FullName == typeof(NullableAttribute).FullName)
                {
                    var blob = reader.GetBlobReader(attribute.Value);
                    if (blob.ReadUInt16() != 1)
                    {
                        throw new BadImageFormatException("Invalid nullable attribute prolog.");
                    }
                    var contract = module.ResolveType(MetadataTokens.GetToken(implementation.Interface), definition.GetGenericArguments(), null);
                    declarations[contract] = constructor.GetParameters()[0].ParameterType == typeof(byte)
                        ? [blob.ReadByte()]
                        : blob.ReadBytes(blob.ReadInt32());
                    break;
                }
            }
        }
        return declarations;
    }
#endif
}
