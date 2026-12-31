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
    private TypeUseContext _types = new();
    private VocabCollection _usedVocabs;
    private readonly JsonPolymorphismSettings _polymorphism;
    private readonly Dictionary<Type, ApiShape> _apiShapes = new();
    private readonly Dictionary<Type, string> _typeNames = new();
    private readonly HashSet<string> _reservedNames = new();
    private readonly HashSet<string> _emittedDeclarations = new();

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
        _apiShapes.Clear();
        _typeNames.Clear();
        _reservedNames.Clear();
        _emittedDeclarations.Clear();
        _types = new TypeUseContext();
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

        if (type == typeof(JsonElement))
        {
            string name = InterfaceName(type, result: false);
            _writer.Type(name).Space().Assign().Space()
                .Append($"string | number | boolean | {{ [key: string]: {name} | null }} | ({name} | null)[]").EOS();
            AddExported(type);
            return this;
        }

        Type? baseClass = type.BaseClass();
        if (baseClass is not null)
        {
            ExportClass(baseClass);
        }

        _apiShapes.TryGetValue(type, out var shape);
        if (shape is null || shape.Argument)
        {
            ExportDeclaration(type, baseClass, result: false);
        }
        if (shape?.Result == true)
        {
            ExportDeclaration(type, baseClass, result: true);
        }
        AddExported(type);

        if (IncludeSubclasses)
        {
            AddPending(shape?.Subclasses ?? type.Subclasses());
            AddPending(type.Implementors());
        }

        return this;
    }

    private void ExportDeclaration(Type type, Type? baseClass, bool result)
    {
        string name = InterfaceName(type, result);
        if (!_emittedDeclarations.Add(name))
        {
            return;
        }
        var members = GetMembers(type, result);
        string? baseClassName = baseClass is null ? null : InterfaceName(baseClass, result);
        if (baseClass is not null && members is not null && GetMembers(baseClass, result) is { } inherited)
        {
            // Constructor binding is specific to the concrete type. Only extend a base
            // whose inputs are still accepted; otherwise emit the concrete inputs in full.
            if (inherited.All(pair => members.TryGetValue(pair.Key, out var input) &&
                CanInheritInput(pair.Key, input, pair.Value)))
            {
                foreach (MemberInfo member in inherited.Keys)
                {
                    members.Remove(member);
                }
            }
            else
            {
                baseClassName = null;
            }
        }

        ExportComments(type);
        _writer.BeginInterface(name, baseClassName);
        {
            _writer.PushIndent();

            if (_polymorphism.IncludeDiscriminator && baseClass is not null)
            {
                ExportDiscriminator(type);
            }
            ExportMembers(type, members, result);

            _writer.PopIndent();
        }
        _writer.EndInterface();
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

        var methods = type.GetMethods(MemberFlags);
        string name = TypeName(type);
        ClassifyApiTypes(methods);
        ExportComments(type);
        _writer.BeginInterface(name);
        _writer.PushIndent();
        foreach (var method in methods)
        {
            ExportMethod(method);
        }
        _writer.PopIndent();
        _writer.EndInterface();
        AddExported(type);

        // The pending queue deduplicates by CLR type. A later API can still need
        // a second declaration for a type already written in the other direction.
        foreach (var shape in _apiShapes.Values)
        {
            Type declared = shape.Contract.Type;
            if (IsExported(declared) && shape.InputName != shape.ResultName)
            {
                if (shape.Argument)
                {
                    ExportDeclaration(declared, declared.BaseClass(), result: false);
                }
                if (shape.Result)
                {
                    ExportDeclaration(declared, declared.BaseClass(), result: true);
                }
            }
        }
        ExportPending();

        return this;
    }

    private TypescriptExporter ExportEnumAsEnum(Type type)
    {
        string typeName = TypeName(type);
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
        string typeName = TypeName(type);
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

    private sealed class ApiShape(JsonTypeInfo contract, Type[] subclasses)
    {
        public JsonTypeInfo Contract { get; } = contract;
        public Type[] Subclasses { get; } = subclasses;
        public bool Argument;
        public bool Result;
        public string? InputName;
        public string? ResultName;
        public HashSet<ApiShape> Containers { get; } = new();
    }

    private void ClassifyApiTypes(MethodInfo[] methods)
    {
        var expanded = new HashSet<(Type, bool)>();
        var discovered = new Queue<Type>();
        var pending = new Queue<(Type Type, bool Result, ApiShape? Container, bool Inherited)>();
        foreach (var method in methods)
        {
            foreach (var parameter in method.GetParameters())
            {
                pending.Enqueue((parameter.ParameterType, false, null, false));
            }
            pending.Enqueue((method.ReturnType, true, null, false));
        }
        while (pending.Count > 0 || discovered.Count > 0)
        {
            // Finish explicit uses first. Other discovered classes expose results,
            // not inputs, and their members can introduce further dependencies.
            if (pending.Count == 0)
            {
                Type child = discovered.Dequeue();
                if (!_apiShapes.ContainsKey(child))
                {
                    pending.Enqueue((child, true, null, true));
                }
                continue;
            }
            var (declared, result, container, inherited) = pending.Dequeue();
            Type type = Unwrap(declared);
            type = type.GetNullableValueType() ?? type;
            if (type.IsFreeFormJson())
            {
                TypeName(typeof(JsonElement));
                continue;
            }
            if (type.ContainsGenericParameters || _nonExportTypes.Contains(type) ||
                Typescript.Types.ToPrimitive(type) is not null || TypeNameMapper?.Invoke(type) is not null)
            {
                continue;
            }
            if (!_apiShapes.TryGetValue(type, out var shape))
            {
                string name = TypeName(type);
                if (type.IsEnum)
                {
                    continue;
                }
                var subclasses = IncludeSubclasses ? type.Subclasses().ToArray() : Array.Empty<Type>();
                foreach (Type child in subclasses)
                {
                    discovered.Enqueue(child);
                }
                shape = new ApiShape(s_inputOptions.GetTypeInfo(type), subclasses);
                if (IsExported(type))
                {
                    // A standalone schema written before this API is an input.
                    shape.Argument = true;
                    shape.InputName = name;
                }
                _apiShapes.Add(type, shape);
            }
            if (container is not null)
            {
                shape.Containers.Add(container);
            }
            if (!inherited && IncludeSubclasses && shape.Contract.PolymorphismOptions is { } options &&
                expanded.Add((type, result)))
            {
                foreach (var derived in options.DerivedTypes)
                {
                    pending.Enqueue((derived.DerivedType, result, null, false));
                }
            }
            if (result ? shape.Result : shape.Argument)
            {
                continue;
            }
            shape.Result |= result;
            shape.Argument |= !result;
            if (type.BaseClass() is { } parent)
            {
                pending.Enqueue((parent, result, null, true));
            }
            foreach (var property in shape.Contract.Properties)
            {
                if (result ? IsOutput(property) : IsInput(property, shape.Contract))
                {
                    pending.Enqueue((property.PropertyType, result, shape, false));
                }
            }
        }

        // Propagate differing child contracts through wrappers, including cycles.
        var split = new HashSet<ApiShape>();
        var different = new Queue<ApiShape>(_apiShapes.Values.Where(shape =>
            shape.Argument && shape.Result && !SameApiShape(shape.Contract)));
        while (different.Count > 0)
        {
            var shape = different.Dequeue();
            if (shape.Argument && shape.Result && split.Add(shape))
            {
                foreach (var parent in shape.Containers)
                {
                    different.Enqueue(parent);
                }
            }
        }

        // Never rename a declaration referenced by a previous API. Reserve all
        // real type names before assigning suffixes to the extra projections.
        foreach (var shape in _apiShapes.Values)
        {
            string name = TypeName(shape.Contract.Type);
            if (shape.Result)
            {
                shape.ResultName ??= split.Contains(shape) && shape.InputName is not null
                    ? AllocateName(name + "Result") : name;
            }
            if (shape.Argument)
            {
                shape.InputName ??= split.Contains(shape) ? AllocateName(name + "Input") : name;
            }
        }
    }

    private bool SameApiShape(JsonTypeInfo contract)
    {
        foreach (var property in contract.Properties)
        {
            bool input = IsInput(property, contract);
            if (input != IsOutput(property))
            {
                return false;
            }
            if (!input || property.AttributeProvider is not MemberInfo member)
            {
                continue;
            }
            var (argument, inputOptional, inputNullable) = MemberShape(member, property.PropertyType, property, result: false);
            var (result, outputOptional, outputNullable) = MemberShape(member, property.PropertyType, null, result: true);
            if (inputOptional != outputOptional || inputNullable != outputNullable)
            {
                return false;
            }
            while (argument.Type.IsDictionary(out _, out var element) || argument.Type.IsArrayLike(out element))
            {
                argument = argument.Element(element);
                result = result.Element(element);
                if (argument.IsNullable != result.IsNullable)
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static bool IsOutput(JsonPropertyInfo property) =>
        property.Get is not null && property.AttributeProvider is MemberInfo member &&
        member.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition != JsonIgnoreCondition.WhenWriting;

    private Dictionary<MemberInfo, JsonPropertyInfo?>? GetMembers(Type type, bool result)
    {
        if (type.ContainsGenericParameters)
        {
            return null;
        }
        JsonTypeInfo contract = _apiShapes.TryGetValue(type, out var shape)
            ? shape.Contract : s_inputOptions.GetTypeInfo(type);
        if (contract.Kind != JsonTypeInfoKind.Object)
        {
            return null;
        }
        var members = new Dictionary<MemberInfo, JsonPropertyInfo?>();
        foreach (var property in contract.Properties)
        {
            if (property.AttributeProvider is not MemberInfo member)
            {
                continue;
            }
            if (result ? IsOutput(property) : IsInput(property, contract))
            {
                members.Add(member, result ? null : property);
            }
        }
        return members;
    }

    private static bool CanAssign(JsonPropertyInfo property) =>
        property.Set is not null || (property.Get is not null && property.AssociatedParameter is not null);

    internal static bool IsInput(JsonPropertyInfo property, JsonTypeInfo contract, bool allowPopulate = true)
    {
        if (CanAssign(property))
        {
            return true;
        }
        if (!allowPopulate || property.Get is null ||
            (property.ObjectCreationHandling ?? contract.PreferredPropertyObjectCreationHandling) != JsonObjectCreationHandling.Populate ||
            property.PropertyType.IsValueType)
        {
            return false;
        }
        JsonTypeInfo target = contract.Options.GetTypeInfo(property.PropertyType);
        return target.Kind == JsonTypeInfoKind.Object || target.CreateObject is not null;
    }

    private bool CanInheritInput(MemberInfo member, JsonPropertyInfo? input, JsonPropertyInfo? inherited)
    {
        if (input is null || inherited is null)
        {
            return input == inherited;
        }
        if (input.IsRequired != inherited.IsRequired || CanAssign(input) != CanAssign(inherited))
        {
            return false;
        }
#if NET6_0_OR_GREATER
        if (input.AssociatedParameter is not null || inherited.AssociatedParameter is not null)
        {
            return SameNullability(_types.GetNullability(member, input), _types.GetNullability(member, inherited));
        }
#endif
        return true;
    }

#if NET6_0_OR_GREATER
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

    private void ExportMembers(Type type, Dictionary<MemberInfo, JsonPropertyInfo?>? inputs, bool result)
    {
        IEnumerable<MemberInfo> members = inputs?.Keys ?? type.GetProperties(MemberFlags)
            .Cast<MemberInfo>().Concat(type.GetFields(MemberFlags)).Where(member => !member.IsIgnore());
        foreach (MemberInfo member in members)
        {
            if (member is PropertyInfo property && !property.IsAbstract())
            {
                ExportVariable(property, property.PropertyType, inputs?[member], result);
            }
            else if (member is FieldInfo field)
            {
                ExportVariable(field, field.FieldType, inputs?[member], result);
            }
        }
    }

    private void ExportMethod(MethodInfo methodInfo)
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
        _writer.EndMethodDeclare(NullableDataType(_types.Parameter(methodInfo.ReturnParameter), result: true));
    }

    private TypescriptExporter ExportComments(MemberInfo member, bool optional = false)
    {
        if (IncludeComments)
        {
            foreach (var comment in member.Comments())
            {
                _writer.SOL().Comment(comment);
            }
            if (!optional && member.IsRequired())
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

    private (TypeUse Use, bool Optional, bool Nullable) MemberShape(
        MemberInfo member, Type type, JsonPropertyInfo? input, bool result)
    {
        var variable = _types.Member(member, type, input, read: result);
        bool allowsNull = variable.AllowsNull(member);
        if (result)
        {
            switch (member.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition)
            {
                case JsonIgnoreCondition.WhenWritingDefault:
                case JsonIgnoreCondition.WhenWritingNull:
                    return (variable, true, false);
                case JsonIgnoreCondition.Never:
                    return (variable, false, allowsNull);
            }
        }
        bool optional = allowsNull && !(input?.IsRequired ?? member.IsRequired());
        // Populate can add nullable elements, but cannot replace a getter with null.
        return (variable, optional, allowsNull && (input is null || CanAssign(input)));
    }

    private void ExportVariable(MemberInfo member, Type type, JsonPropertyInfo? input, bool result)
    {
        var (variable, optional, nullable) = MemberShape(member, type, input, result);
        ExportComments(member, optional);
        _writer.SOL().Name(PropertyKey(member), optional).Colon().Space();
        if (!variable.Type.IsString() || !ExportJsonVocab(member))
        {
            _writer.Name(DataType(variable, result));
        }
        if (nullable)
        {
            _writer.Space().Or().Space().Append("null");
        }
        _writer.EOS();
    }

    private void ExportParameter(ParameterInfo parameter, int i, int count)
    {
        var type = _types.Parameter(parameter);
        // Programs bind by position. A nullable annotation does not make a slot optional.
        _writer.Parameter(parameter.Name, DataType(type, result: false, argument: true), i, count);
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

    private string NullableDataType(TypeUse use, bool result) => DataType(use, result) + (use.IsNullable ? " | null" : "");

    private string DataType(TypeUse use, bool result, bool argument = false)
    {
        Type type = use.Type;
        if (type.IsTask())
        {
            return NullableDataType(new TypeUse(type.GetGenericType() ?? typeof(void)), result);
        }

        if (type.IsDictionary(out Type keyType, out Type valueType))
        {
            return $"Record<{MapKeyType(keyType)}, {NullableDataType(use.Element(valueType), result)}>";
        }

        if (type.IsArrayLike(out Type elementType))
        {
            TypeUse element = use.Element(elementType);
            string name = DataType(element, result, argument);
            // Bare nulls are unsupported until we enter an object or dictionary.
            return (element.IsNullable && !argument ? $"({name} | null)" : name) + Typescript.Punctuation.Array;
        }

        string? typeName = null;
        if (TypeNameMapper is not null)
        {
            typeName = TypeNameMapper(type);
        }
        if (typeName is null && type.IsFreeFormJson())
        {
            // Describe the JSON value, not JsonElement's CLR accessors.
            AddPending(typeof(JsonElement));
            return InterfaceName(typeof(JsonElement), result);
        }
        if (typeName is null)
        {
            typeName = Typescript.Types.ToPrimitive(type);
        }
        if (string.IsNullOrEmpty(typeName))
        {
            typeName = InterfaceName(type, result, useMapper: false);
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

    private string AllocateName(string stem)
    {
        string name = stem;
        for (int suffix = 2; !_reservedNames.Add(name); ++suffix)
        {
            name = stem + suffix;
        }
        return name;
    }

    private string TypeName(Type type)
    {
        if (!_typeNames.TryGetValue(type, out string name))
        {
            name = AllocateName(type.GenerateInterfaceName());
            _typeNames.Add(type, name);
        }
        return name;
    }

    private string InterfaceName(Type type, bool result, bool useMapper = true)
    {
        if (useMapper && TypeNameMapper?.Invoke(type) is { } mapped)
        {
            return mapped;
        }
        if (_apiShapes.TryGetValue(type, out var shape))
        {
            return (result ? shape.ResultName : shape.InputName) ?? TypeName(type);
        }
        return TypeName(type);
    }

    private static Type Unwrap(Type type)
    {
        if (type.IsTask())
        {
            type = type.GetGenericType() ?? typeof(void);
        }
        while (type.IsDictionary(out _, out var element) || type.IsArrayLike(out element))
        {
            type = element;
        }
        return type;
    }

    protected override bool ShouldExport(Type type, out Type typeToExport)
    {
        type = Unwrap(type);
        typeToExport = type;
        return !type.IsPrimitive &&
               !type.IsNullableValueType() &&
               !_nonExportTypes.Contains(type);
    }
}
