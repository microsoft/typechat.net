// Copyright (c) Microsoft. All rights reserved.

using System.Text.Json.Serialization.Metadata;

namespace Microsoft.TypeChat.Schema;

/// <summary>
/// Export NET Types to schema for JSON objects. The schema is expressed in Typescript and passed to
/// JsonTranslators
/// 
/// Typescript is a concise and expressive schema definition language, making it easy to to express the
/// shape and structure of Json. We want language models to translate user requests into JSON
/// of a particular shape that is defined by a schema. We then want to deserialize this JSON into strong
/// types and validate the types for correctness.
///
/// The exporter is written entirely in C# and does not depend on any Typescript components.
/// It is also intended to support scenarios where every request has a different schema that is contextual.
/// 
/// The exporter has limitations because Type systems are complex. It aims to support common scenarios.
///  - Will export classes, enums, value types, properties, fields etc.. including inheritance, mapped to their Typescript base types
///  - Obeys nullable and '?' annotations in C#
///  - Incorporates Serialization attributes such as JsonPropertyName and JsonIgnore
///  - Vocabularies: this is a new concept that greatly simplifies Json programming
///  - Json Polymorphism is supported. But polymorphism Json serialiezer attributes are currently not looked at
///  By default, the discriminator used to support polymorphism must be the same as the typename
/// 
/// You can always author the Typescript schema by hand and give it to the JsonTranslator using a suitable
/// constructor overload
/// </summary>
public class TypescriptExporter : TypeExporter<Type>
{
    /// <summary>
    /// Export the given .NET type as schema... expressed in Typescript
    /// </summary>
    /// <param name="type"></param>
    /// <param name="knownVocabs"></param>
    /// <returns></returns>
    public static TypescriptSchema GenerateSchema(Type type, IVocabCollection? knownVocabs = null)
    {
        using StringWriter writer = new StringWriter();
        TypescriptExporter exporter = new TypescriptExporter(writer);
        if (knownVocabs is not null)
        {
            exporter.Vocabs = knownVocabs;
        }
        exporter.Export(type);
        string schema = writer.ToString();
        return new TypescriptSchema(type, schema, exporter.UsedVocabs);
    }

    /// <summary>
    /// Export the given API interface as Typescript
    /// </summary>
    /// <param name="type">Must be an interface</param>
    /// <returns>A typescript schema</returns>
    public static TypescriptSchema GenerateAPI(Type type)
    {
        using StringWriter writer = new StringWriter();
        TypescriptExporter exporter = new TypescriptExporter(writer);
        exporter.ExportAPI(type);
        string schema = writer.ToString();
        return new TypescriptSchema(type, schema, exporter.UsedVocabs);
    }

    private const BindingFlags MemberFlags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
    private static readonly JsonSerializerOptions s_inputOptions = new()
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        IncludeFields = true,
        IgnoreReadOnlyFields = true
    };

    private readonly TypescriptWriter _writer;
    private readonly HashSet<Type> _nonExportTypes;
    private TypescriptVocabExporter? _vocabExporter;
#if NET6_0_OR_GREATER
    private NullabilityInfoContext _nullableInfo;
#endif
    private VocabCollection _usedVocabs;
    private readonly JsonPolymorphismSettings _polymorphism;
    private bool _exportingApi;

    public TypescriptExporter(TextWriter writer)
        : this(new TypescriptWriter(writer))
    {
    }

    public TypescriptExporter(TypescriptWriter writer)
        : base()
    {
        ArgumentVerify.ThrowIfNull(writer, nameof(writer));
        _writer = writer;
        _nonExportTypes = new HashSet<Type>()
        {
            typeof(object),
            typeof(string),
            typeof(Array),
            typeof(Nullable<>),
            typeof(Task)
        };
        _polymorphism = new JsonPolymorphismSettings();
#if NET6_0_OR_GREATER
        _nullableInfo = new NullabilityInfoContext();
#endif
    }

    /// <summary>
    /// Typescript writer the exporter is using
    /// </summary>
    public TypescriptWriter Writer => _writer;

    //
    // Use this to *customize* how a .NET Type Name is mapped to a Typescript type name
    // Return null if you can't map and defaults are used.
    //
    public Func<Type, string?> TypeNameMapper { get; set; }

    /// <summary>
    /// Customize how Json Polymorphism is supported in schemas
    /// </summary>
    public JsonPolymorphismSettings PolymorphismSettings { get; set; }

    /// <summary>
    /// Should export subclasses of a given type: automatically exporting type hierarchies?
    /// Default is true
    /// </summary>
    public bool IncludeSubclasses { get; set; } = true;

    /// <summary>
    /// Include comments? You can provide includable comments using the [Comment] attribute
    /// Default is true
    /// </summary>
    public bool IncludeComments { get; set; } = true;

    /// <summary>
    /// Export enums as string literals? Typescript allows that and in some situations, this works
    /// better with the some models
    /// Default is false
    /// </summary>
    public bool EnumsAsLiterals { get; set; } = false;

    /// <summary>
    /// Ignore these types during export
    /// </summary>
    public HashSet<Type> TypesToIgnore => _nonExportTypes;

    public IVocabCollection Vocabs
    {
        get
        {
            return _vocabExporter?.Vocabs;
        }
        set
        {
            if (value is not null)
            {
                _vocabExporter = new TypescriptVocabExporter(_writer, value);
            }
            else
            {
                _vocabExporter = null;
            }
        }
    }

    public VocabCollection? UsedVocabs => _usedVocabs;

    public override void Clear()
    {
        base.Clear();
        _writer.Clear();
        _vocabExporter?.Clear();

#if NET6_0_OR_GREATER
        _nullableInfo = new NullabilityInfoContext();
#endif
    }

    public override void ExportPending()
    {
        base.ExportPending();
        _vocabExporter?.ExportPending();
    }

    public override void ExportType(Type type)
    {
        if (type.IsDictionary(out _, out Type valueType))
        {
            AddPending(valueType);
        }
        else if (type.IsArrayLike(out Type elementType))
        {
            AddPending(elementType);
        }
        else if (type.IsEnum)
        {
            ExportEnum(type);
        }
        else
        {
            ExportClass(type);
        }
    }

    public TypescriptExporter ExportClass(Type type)
    {
        ArgumentVerify.ThrowIfNull(type, nameof(type));
        // Export both reference types (classes) and non-enum value types (structs) as interfaces:
        // System.Text.Json serializes a struct's public fields/properties into a JSON object exactly
        // like a class (e.g. KeyValuePair<K,V> => { Key, Value }, a custom Money => { Amount, Currency }).
        // Enums are routed to ExportEnum before they reach here, and scalar value types that Json writes
        // as a single value (Guid, DateTime, DateTimeOffset, ...) are mapped to primitives in
        // Typescript.Types.ToPrimitive, so only genuine object-like structs arrive at this point.
        if (!type.IsClass && (!type.IsValueType || type.IsPrimitive || type.IsEnum))
        {
            ArgumentVerify.Throw($"{type.Name} must be a class or struct");
        }

        if (IsExported(type))
        {
            return this;
        }

        var inputs = GetInputMembers(type);
        Type? baseClass = type.BaseClass();
        string baseClassName = null;
        if (baseClass is not null)
        {
            ExportClass(baseClass);
            baseClassName = InterfaceName(baseClass);
            if (inputs is not null && GetInputMembers(baseClass) is { } inherited)
            {
                // Constructor binding is specific to the concrete type. Only extend a base
                // whose inputs are still accepted; otherwise emit the concrete inputs in full.
                if (inherited.All(pair => inputs.TryGetValue(pair.Key, out var input) &&
                    CanInheritInput(pair.Key, input, pair.Value)))
                {
                    foreach (MemberInfo member in inherited.Keys)
                    {
                        inputs.Remove(member);
                    }
                }
                else
                {
                    baseClassName = null;
                }
            }
        }
        string typeName = InterfaceName(type);

        ExportComments(type);
        _writer.BeginInterface(typeName, baseClassName);
        {
            _writer.PushIndent();

            if (_polymorphism.IncludeDiscriminator && baseClass is not null)
            {
                ExportDiscriminator(type);
            }
            ExportMembers(type, inputs);

            _writer.PopIndent();
        }
        _writer.EndInterface();

        AddExported(type);

        if (IncludeSubclasses)
        {
            AddPending(type.Subclasses());
            AddPending(type.Implementors());
        }

        return this;
    }

    public TypescriptExporter ExportEnum(Type type)
    {
        ArgumentVerify.ThrowIfNull(type, nameof(type));
        if (!type.IsEnum)
        {
            ArgumentVerify.Throw($"{type.Name} must be Enum");
        }

        if (IsExported(type))
        {
            return this;
        }

        if (EnumsAsLiterals)
        {
            ExportEnumAsLiterals(type);
        }
        else
        {
            ExportEnumAsEnum(type);
        }
        AddExported(type);

        return this;
    }

    /// <summary>
    /// Export an API as an interface, but will not automatically export interfaces that are inherited from
    /// </summary>
    public TypescriptExporter ExportAPI(Type type)
    {
        ArgumentVerify.ThrowIfNull(type, nameof(type));
        if (!type.IsInterface)
        {
            ArgumentVerify.Throw($"{type.Name} must be an interface");
        }

        if (IsExported(type))
        {
            return this;
        }

        string typeName = type.Name;
        ExportComments(type);
        _writer.BeginInterface(typeName);
        {
            _writer.PushIndent();
            ExportMethods(type);
            _writer.PopIndent();
        }
        _writer.EndInterface();

        AddExported(type);
        _exportingApi = true;
        try
        {
            ExportPending();
        }
        finally
        {
            _exportingApi = false;
        }

        return this;
    }

    private TypescriptExporter ExportEnumAsEnum(Type type)
    {
        string typeName = type.Name;
        ExportComments(type);
        _writer.Enum(typeName).Space().StartBlock();
        {
            _writer.PushIndent();
            ExportEnumValues(type);
            _writer.PopIndent();
        }
        _writer.EndBlock();
        return this;
    }

    private TypescriptExporter ExportEnumAsLiterals(Type type)
    {
        string typeName = type.Name;
        ExportComments(type);
        _writer.Type(typeName).Space().Assign().EOL();
        {
            ExportEnumLiterals(type);
        }
        _writer.EOL();
        return this;
    }

    private TypescriptExporter ExportEnumLiterals(Type type)
    {
        if (!IncludeComments)
        {
            _writer.Literals(Enum.GetNames(type)).Semicolon();
            return this;
        }
        string[] names = Enum.GetNames(type);
        var fields = type.GetFields();
        for (int i = 0; i < names.Length; ++i)
        {
            _writer.SOL();
            {
                ExportComments(fields[i + 1]);
                _writer.Literal(names[i]);
                if (i < names.Length - 1)
                {
                    _writer.Space().Or();
                }
                else
                {
                    _writer.Semicolon();
                }
            }
            _writer.EOL();
        }
        return this;
    }

    private TypescriptExporter ExportEnumValues(Type type)
    {
        string[] names = Enum.GetNames(type);
        var fields = type.GetFields();
        for (int i = 0; i < names.Length; ++i)
        {
            ExportComments(fields[i + 1]);
            _writer.SOL();
            {
                _writer.Name(names[i]);
                if (i < names.Length - 1)
                {
                    _writer.Comma();
                }
            }
            _writer.EOL();
        }
        return this;
    }

    private Dictionary<MemberInfo, JsonPropertyInfo>? GetInputMembers(Type type)
    {
        // API return types and non-object contracts use the existing reflection export.
        if (_exportingApi || type.ContainsGenericParameters)
        {
            return null;
        }
        JsonTypeInfo contract = s_inputOptions.GetTypeInfo(type);
        if (contract.Kind != JsonTypeInfoKind.Object)
        {
            return null;
        }
        return contract.Properties
            .Where(property => property.AttributeProvider is MemberInfo && IsInput(property, contract))
            .ToDictionary(property => (MemberInfo)property.AttributeProvider);
    }

    private static bool IsInput(JsonPropertyInfo property, JsonTypeInfo contract)
    {
        if (property.Set is not null)
        {
            return true;
        }
        if (property.Get is null)
        {
            return false;
        }
        if (property.AssociatedParameter is not null)
        {
            return true;
        }
        if ((property.ObjectCreationHandling ?? contract.PreferredPropertyObjectCreationHandling) != JsonObjectCreationHandling.Populate ||
            property.PropertyType.IsValueType)
        {
            return false;
        }
        JsonTypeInfo target = s_inputOptions.GetTypeInfo(property.PropertyType);
        return target.Kind == JsonTypeInfoKind.Object || target.CreateObject is not null;
    }

    private bool CanInheritInput(MemberInfo member, JsonPropertyInfo input, JsonPropertyInfo inherited)
    {
        if (input.IsRequired != inherited.IsRequired)
        {
            return false;
        }
#if NET6_0_OR_GREATER
        if (input.AssociatedParameter is not null || inherited.AssociatedParameter is not null)
        {
            return SameNullability(GetNullability(member, input), GetNullability(member, inherited));
        }
#endif
        return true;
    }

#if NET6_0_OR_GREATER
    private NullabilityInfo GetNullability(MemberInfo member, JsonPropertyInfo? input) =>
        input?.AssociatedParameter?.AttributeProvider is ParameterInfo parameter
            ? _nullableInfo.Create(parameter)
            : member is PropertyInfo property ? _nullableInfo.Create(property) : _nullableInfo.Create((FieldInfo)member);

    private static bool SameNullability(NullabilityInfo? left, NullabilityInfo? right)
    {
        if (left is null || right is null)
        {
            return left == right;
        }
        return left.Type == right.Type && left.WriteState == right.WriteState &&
            SameNullability(left.ElementType, right.ElementType) &&
            left.GenericTypeArguments.Zip(right.GenericTypeArguments).All(pair => SameNullability(pair.First, pair.Second));
    }
#endif

    private void ExportMembers(Type type, Dictionary<MemberInfo, JsonPropertyInfo>? inputs)
    {
        IEnumerable<MemberInfo> members = inputs?.Keys ?? type.GetProperties(MemberFlags)
            .Cast<MemberInfo>().Concat(type.GetFields(MemberFlags)).Where(member => !member.IsIgnore());
        foreach (MemberInfo member in members)
        {
            if (member is PropertyInfo property && !property.IsAbstract())
            {
                ExportComments(property);
                ExportVariable(property, property.PropertyType, inputs?[member]);
            }
            else if (member is FieldInfo field)
            {
                ExportComments(field);
                ExportVariable(field, field.FieldType, inputs?[member]);
            }
        }
    }

    private TypescriptExporter ExportMethods(Type type)
    {
        MethodInfo[] methods = type.GetMethods(MemberFlags);
        foreach (var method in methods)
        {
            ExportMethod(method);
        }
        return this;
    }

    private TypescriptExporter ExportMethod(MethodInfo methodInfo)
    {
        ExportComments(methodInfo);
        _writer.BeginMethodDeclare(methodInfo.Name);
        {
            ParameterInfo[] parameters = methodInfo.GetParameters();
            for (int i = 0; i < parameters.Length; ++i)
            {
                ParameterInfo parameter = parameters[i];
                ExportParameter(parameter, i, parameters.Length);
            }
        }
        _writer.EndMethodDeclare(DataType(methodInfo.ReturnType), methodInfo.ReturnType.IsNullableValueType());
        return this;
    }

    private TypescriptExporter ExportComments(MemberInfo member)
    {
        if (IncludeComments)
        {
            foreach (var comment in member.Comments())
            {
                _writer.SOL().Comment(comment);
            }
            if (member.IsRequired())
            {
                _writer.SOL().Comment("Required");
            }
        }
        return this;
    }

    private static string PropertyKey(MemberInfo member)
    {
        string name = member.PropertyName();
        return name.Length > 0 && !char.IsDigit(name[0]) && name.All(c => char.IsLetterOrDigit(c) || c is '_' or '$')
            ? name
            : JsonSerializer.Serialize(name);
    }

    private void ExportVariable(MemberInfo member, Type type, JsonPropertyInfo? input)
    {
#if NET6_0_OR_GREATER
        var variable = new TypeUse(GetNullability(member, input));
#else
        var variable = new TypeUse(type);
#endif
        bool allowsNull = variable.IsNullable && !member.IsDefined(typeof(RequiredAttribute));
        bool optional = allowsNull && !(input?.IsRequired ?? member.IsRequired());
        _writer.SOL().Name(PropertyKey(member), optional).Colon().Space();
        if (!variable.Type.IsString() || !ExportJsonVocab(member))
        {
            _writer.Name(DataType(variable));
        }
        if (allowsNull && input is not null)
        {
            _writer.Space().Or().Space().Append("null");
        }
        _writer.EOS();
    }

    private TypescriptExporter ExportParameter(ParameterInfo parameter, int i, int count)
    {
        Type type = parameter.ParameterType;
        Type actualType;
        bool isNullable;
        if (type.IsValueType)
        {
            Type? nullableType = type.GetNullableValueType();
            isNullable = nullableType is not null;
            actualType = isNullable ? nullableType : type;
        }
        else
        {
            actualType = type;
            isNullable = IsNullableRef(parameter);
        }
        _writer.Parameter(
            parameter.Name,
            DataType(type),
            i,
            count,
            nullable: isNullable
            );
        AddPending(type);
        return this;
    }

    private bool ExportJsonVocab(MemberInfo member)
    {
        JsonVocabAttribute? vocabAttr = member.JsonVocabAttribute();
        if (vocabAttr is null)
        {
            // No vocab
            return false;
        }
        IVocab? vocab = null;
        NamedVocab? vocabType = null;
        if (vocabAttr.HasVocab)
        {
            // VocabAttribute has hardcoded vocabulary
            vocab = vocabAttr.Vocab;
            if (vocabAttr.HasName)
            {
                vocabType = new NamedVocab(vocabAttr.Name, vocab);
            }
        }
        else
        {
            // Resolve vocabulary from an external source
            vocabType = _vocabExporter?.Vocabs.Get(vocabAttr.Name);
            vocab = vocabType?.Vocab;
        }

        if (vocabAttr.Inline)
        {
            if (vocab is null)
            {
                // No vocab
                throw new SchemaException(SchemaException.ErrorCode.VocabNotFound, $"Vocabulary {vocabAttr.Name} not found");
            }
            _writer.Literals(vocab.Strings());
        }
        else
        {
            if (vocabType is null)
            {
                // No vocab
                SchemaException.ThrowVocabNotFound(vocabAttr.Name);
            }
            _writer.Name(vocabType.Name);
            _vocabExporter.AddPending(vocabType);
        }

        if (!vocabAttr.HasPropertyName)
        {
            vocabAttr.PropertyName = member.PropertyName();
        }

        if (vocabType is not null && vocabAttr.Enforce)
        {
            _usedVocabs ??= new VocabCollection();
            _usedVocabs.Add(vocabType);
        }

        return true;
    }

    protected virtual TypescriptExporter ExportDiscriminator(Type type)
    {
        if (!type.IsAbstract)
        {
            string discriminator = (_polymorphism.DiscriminatorGenerator is not null) ?
                                    _polymorphism.DiscriminatorGenerator(type) :
                                    $"'{type.Name}'";

            _writer.SOL();
            _writer.Variable("$type", discriminator);
            if (_polymorphism.IncludeComment)
            {
                _writer.Comment("Always emit first");
            }
            else
            {
                _writer.EOL();
            }
        }
        return this;
    }

    private string DataType(Type type) => DataType(new TypeUse(type));

    private string DataType(TypeUse use)
    {
        Type type = use.Type;
        if (type.IsTask())
        {
            return DataType(type.GetGenericType() ?? typeof(void));
        }

        if (type.IsDictionary(out Type keyType, out Type valueType))
        {
            TypeUse value = use.Element(valueType);
            string valueName = DataType(value);
            return $"Record<{MapKeyType(keyType)}, {valueName}{(value.IsNullable ? " | null" : "")}>";
        }

        if (type.IsArrayLike(out Type elementType))
        {
            TypeUse element = use.Element(elementType);
            string name = DataType(element);
            return (element.IsNullable ? $"({name} | null)" : name) + Typescript.Punctuation.Array;
        }

        string? typeName = null;
        if (TypeNameMapper is not null)
        {
            typeName = TypeNameMapper(type);
        }
        if (typeName is null)
        {
            typeName = Typescript.Types.ToPrimitive(type);
        }
        if (string.IsNullOrEmpty(typeName))
        {
            typeName = InterfaceName(type, false);
            AddPending(type);
        }
        return typeName;
    }

    private static string MapKeyType(Type keyType)
    {
        // JSON object keys are always strings; only numeric keys are represented as 'number'
        string? primitive = Typescript.Types.ToPrimitive(keyType);
        return primitive == Typescript.Types.Number ? Typescript.Types.Number : Typescript.Types.String;
    }

    private string InterfaceName(Type type, bool useMapper = true)
    {
        string? typeName = null;
        if (useMapper && TypeNameMapper is not null)
        {
            typeName = TypeNameMapper(type);
        }

        if (typeName is null)
        {
            typeName = type.GenerateInterfaceName();
        }

        return typeName;
    }

    // The same CLR type can have different nullability at each use, including inside collections.
    private readonly struct TypeUse
    {
        public Type Type { get; }
        public bool IsNullable { get; }

        public TypeUse(Type type)
        {
            Type = type.GetNullableValueType() ?? type;
            IsNullable = Type != type;
        }

#if NET6_0_OR_GREATER
        private readonly NullabilityInfo? _info;
        private readonly Type? _shape;

        public TypeUse(NullabilityInfo info) : this(info.Type)
        {
            _info = info;
            _shape = Type.IsGenericType ? Type.GetGenericTypeDefinition() : null;
            IsNullable = IsNullable || info.WriteState == NullabilityState.Nullable;
        }

        private TypeUse(Type type, Type shape, NullabilityInfo info) : this(type)
        {
            _shape = shape;
            _info = info;
        }
#endif

        public TypeUse Element(Type type)
        {
#if NET6_0_OR_GREATER
            if (_info?.ElementType is { } arrayElement)
            {
                return new TypeUse(arrayElement);
            }
            // Resolve the interface on the open declaration: T in StringMap<T> : Dictionary<string, T>
            // is argument 0, not 1. Keep the binding through nested shapes such as List<T>.
            if (_shape is not null && (_shape.IsDictionary(out _, out var item) || _shape.IsArrayLike(out item)))
            {
                if (item.IsGenericParameter)
                {
                    var child = _info.GenericTypeArguments.ElementAtOrDefault(item.GenericParameterPosition);
                    if (child?.Type == type)
                    {
                        return new TypeUse(child);
                    }
                }
                else if (item.ContainsGenericParameters)
                {
                    return new TypeUse(type, item, _info);
                }
            }
#endif
            return new TypeUse(type);
        }
    }

    private bool IsNullableRef(ParameterInfo pinfo)
    {
#if NET6_0_OR_GREATER
        var info = _nullableInfo.Create(pinfo);
        return info.WriteState == NullabilityState.Nullable;
#else
        // In runtimes older than net6.0, we only support nullable value types (nullable reference types unsupported).
        return pinfo.ParameterType.IsNullableValueType();
#endif
    }

    protected override bool ShouldExport(Type type, out Type typeToExport)
    {
        typeToExport = type;
        if (type.IsTask())
        {
            type = type.GetGenericType() ?? typeof(void);
        }

        if (type.IsPrimitive ||
            type.IsNullableValueType())
        {
            return false;
        }

        // Unwrap arrays, collections and dictionaries down to the underlying element/value type
        while (true)
        {
            if (type.IsDictionary(out _, out Type valueType))
            {
                type = valueType;
            }
            else if (type.IsArrayLike(out Type elementType))
            {
                type = elementType;
            }
            else
            {
                break;
            }
        }

        typeToExport = type;
        return !type.IsPrimitive &&
               !type.IsNullableValueType() &&
               !_nonExportTypes.Contains(type);
    }
}
