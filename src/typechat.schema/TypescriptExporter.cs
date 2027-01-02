// Copyright (c) Microsoft. All rights reserved.

using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json.Nodes;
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
///  - Registered polymorphic bases use their System.Text.Json discriminators.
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
    private VocabCollection? _usedVocabs;
    private readonly VocabCollection _declaredVocabs = new();
    private readonly Dictionary<string, string> _vocabNames = new();
    private readonly Dictionary<Type, List<ApiShape>> _apiShapes = new();
    private readonly Dictionary<Type, string> _typeNames = new();
    private readonly HashSet<string> _reservedNames = new();
    private readonly HashSet<string> _emittedDeclarations = new();
    private string? _jsonArgumentName;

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
    public JsonPolymorphismSettings PolymorphismSettings { get; set; } = new();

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
        _usedVocabs = null;
        _declaredVocabs.Clear();
        _vocabNames.Clear();
        _apiShapes.Clear();
        _typeNames.Clear();
        _reservedNames.Clear();
        _emittedDeclarations.Clear();
        _jsonArgumentName = null;
        _types = new TypeUseContext();
    }

    public override void Export(Type type)
    {
        PrepareStandalone(type);
        base.Export(type);
    }

    private void PrepareStandalone(Type type)
    {
        ArgumentVerify.ThrowIfNull(type, nameof(type));
        // The CLR type may already have been written, but only as an API result.
        var use = Unwrap(new TypeUse(type));
        if (FindShape(use)?.Argument != true)
        {
            PrepareDeclarations([(use, false)], discoveredResults: false);
        }
    }

    public override void ExportPending()
    {
        base.ExportPending();
        if (_jsonArgumentName is not null && _emittedDeclarations.Add(_jsonArgumentName))
        {
            ExportJsonAlias(_jsonArgumentName, argument: true);
        }
        _vocabExporter?.ExportPending();
    }

    public override void ExportType(Type type)
    {
        if (type.IsJsonDom())
        {
            ExportClassCore(type);
        }
        else if (type.IsDictionary(out _, out Type valueType))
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
            ExportClassCore(type);
        }
    }

    public TypescriptExporter ExportClass(Type type)
    {
        PrepareStandalone(type);
        ExportClassCore(type);
        if (_apiShapes.Count > 0)
        {
            // A new input projection can reference types that were never in the result.
            ExportPending();
        }
        return this;
    }

    private void ExportClassCore(Type type)
    {
        // Export both reference types (classes) and non-enum value types (structs) as interfaces:
        // System.Text.Json serializes a struct's public fields/properties into a JSON object exactly
        // like a class (e.g. KeyValuePair<K,V> => { Key, Value }, a custom Money => { Amount, Currency }).
        // Enums are routed to ExportEnum before they reach here, and scalar value types that Json writes
        // as a single value (Guid, DateTime, DateTimeOffset, ...) are mapped to primitives in
        // Typescript.Types.ToPrimitive, so only genuine object-like structs arrive at this point.
        if (!type.IsClass && (!type.IsValueType || type.IsPrimitive || type.IsEnum) &&
            !(type.IsInterface && Polymorphism(type) is not null))
        {
            ArgumentVerify.Throw($"{type.Name} must be a class, struct or registered polymorphic interface");
        }

        if (IsExported(type))
        {
            return;
        }

        if (type.IsJsonDom())
        {
            string name = InterfaceName(type, result: false);
            if (type == typeof(JsonElement))
            {
                ExportJsonAlias(name, argument: false);
            }
            else
            {
                _writer.Type(name).Space().Assign().Space().Name(JsonDataType(type, argument: false)).EOS();
            }
            AddExported(type);
            return;
        }

        Type? baseClass = InterfaceBase(type);
        if (baseClass is not null)
        {
            ExportClassCore(baseClass);
        }

        if (_apiShapes.TryGetValue(type, out var shapes))
        {
            foreach (var shape in shapes)
            {
                ExportProjections(shape, baseClass);
            }
        }
        else
        {
            ExportDeclaration(new TypeUse(type), baseClass, result: false);
        }
        AddExported(type);

        if (IncludeSubclasses)
        {
            AddPending(shapes?[0].Subclasses ?? type.Subclasses());
            AddPending(type.Implementors());
        }
    }

    private void ExportProjections(ApiShape shape, Type? baseClass)
    {
        if (shape.Argument)
        {
            ExportDeclaration(shape.Use, baseClass, result: false);
        }
        if (shape.Result)
        {
            ExportDeclaration(shape.Use, baseClass, result: true);
        }
    }

    private void ExportDeclaration(TypeUse use, Type? baseClass, bool result)
    {
        Type type = use.Type;
        string name = InterfaceName(use, result);
        if (!_emittedDeclarations.Add(name))
        {
            return;
        }
        ExportComments(type);
        if (Polymorphism(type) is { } options)
        {
            ExportUnion(use, name, options, result);
            return;
        }
        var members = GetMembers(type, result);
        string? baseClassName = baseClass is null ? null : InterfaceName(use.Base(baseClass), result);
        if (baseClass is not null && (UsesTypeNameDiscriminator(baseClass) || ExtensionData(members) is not null))
        {
            // Neither a different literal $type nor an index signature widened
            // for a child's named members can override the base declaration.
            baseClassName = null;
        }
        else if (baseClass is not null && members is not null && GetMembers(baseClass, result) is { } inherited)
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

        _writer.BeginInterface(name, baseClassName);
        {
            _writer.PushIndent();

            if (UsesTypeNameDiscriminator(type))
            {
                ExportDiscriminator(type);
            }
            ExportMembers(use, members, result);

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
        var parameters = methods.SelectMany(method => method.GetParameters().Append(method.ReturnParameter));
        PrepareDeclarations(parameters.Select(p => (_types.Parameter(p), p.Position == -1)), discoveredResults: true);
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
        for (int i = 0; i < names.Length; ++i)
        {
            _writer.SOL();
            {
                ExportComments(type.GetField(names[i]));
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
        for (int i = 0; i < names.Length; ++i)
        {
            var field = type.GetField(names[i]);
            ExportComments(field);
            _writer.SOL();
            {
                _writer.Name(field.Name).Space().Assign().Space()
                    .Append(Convert.ToString(field.GetRawConstantValue(), CultureInfo.InvariantCulture));
                if (i < names.Length - 1)
                {
                    _writer.Comma();
                }
            }
            _writer.EOL();
        }
        return this;
    }

    private sealed class ApiShape(TypeUse use, string name, JsonTypeInfo contract, Type[] subclasses)
    {
        public TypeUse Use { get; } = use;
        public string Name { get; } = name;
        public JsonTypeInfo Contract { get; } = contract;
        public Type[] Subclasses { get; } = subclasses;
        public bool Argument;
        public bool Result;
        public string? InputName;
        public string? ResultName;
        public HashSet<ApiShape> Containers { get; } = new();
    }

    private IEnumerable<ApiShape> Shapes => _apiShapes.Values.SelectMany(shapes => shapes);

    private ApiShape? FindShape(TypeUse use) => _apiShapes.TryGetValue(use.Type, out var shapes)
        ? shapes.FirstOrDefault(shape => shape.Use.SameArguments(use)) : null;

    private void PrepareDeclarations(IEnumerable<(TypeUse Use, bool Result)> roots, bool discoveredResults)
    {
        var discovered = new Queue<Type>();
        var pending = new Queue<(TypeUse Use, bool Result, ApiShape? Container)>();
        foreach (var root in roots)
        {
            pending.Enqueue((root.Use, root.Result, null));
        }
        while (pending.Count > 0 || discovered.Count > 0)
        {
            // Finish explicit uses first. Discovering a subclass in an API is
            // not evidence that it is an argument.
            if (pending.Count == 0)
            {
                Type child = discovered.Dequeue();
                if (!_apiShapes.ContainsKey(child))
                {
                    pending.Enqueue((new TypeUse(child), discoveredResults, null));
                }
                continue;
            }
            var (declared, result, container) = pending.Dequeue();
            TypeUse use = Unwrap(declared, result);
            Type type = use.Type;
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
            var shape = FindShape(use);
            if (shape is null)
            {
                string name = TypeName(type);
                if (type.IsEnum)
                {
                    continue;
                }
                if (!_apiShapes.TryGetValue(type, out var shapes))
                {
                    var subclasses = IncludeSubclasses ? type.Subclasses().ToArray() : Array.Empty<Type>();
                    foreach (Type child in subclasses)
                    {
                        discovered.Enqueue(child);
                    }
                    shape = new ApiShape(use, name, s_inputOptions.GetTypeInfo(type), subclasses);
                    if (IsExported(type))
                    {
                        shape.Argument = true;
                        shape.InputName = name;
                    }
                    _apiShapes.Add(type, [shape]);
                }
                else
                {
                    // Closed CLR types erase reference annotations: Box<string?>
                    // and Box<string> share metadata but not their member contracts.
                    shape = new ApiShape(use, AllocateName(name), shapes[0].Contract, shapes[0].Subclasses);
                    shapes.Add(shape);
                }
            }
            if (container is not null)
            {
                shape.Containers.Add(container);
            }
            if (result ? shape.Result : shape.Argument)
            {
                continue;
            }
            shape.Result |= result;
            shape.Argument |= !result;
            if (Polymorphism(type) is { } options)
            {
                foreach (var variant in Variants(type, options, result))
                {
                    pending.Enqueue((new TypeUse(variant.DerivedType), result, shape));
                }
                if (type.IsAbstract)
                {
                    continue;
                }
            }
            if (InterfaceBase(type) is { } parent)
            {
                pending.Enqueue((use.Base(parent), result, null));
            }
            foreach (var property in shape.Contract.Properties)
            {
                if (result ? IsOutput(property) : IsInput(property, shape.Contract))
                {
                    if (property.PropertyType.IsString() && property.AttributeProvider is MemberInfo member &&
                        member.JsonVocabAttribute() is { Inline: false, Name: { Length: > 0 } vocabName })
                    {
                        VocabularyName(vocabName);
                    }
                    var childUse = property.AttributeProvider is MemberInfo source
                        ? _types.Member(use, source, property.PropertyType, result ? null : property, read: result)
                        : new TypeUse(property.PropertyType);
                    pending.Enqueue((childUse, result, shape));
                }
            }
        }

        AllocateProjectionNames();
        // The pending queue deduplicates by CLR type. A later export can still
        // need the other projection of an already emitted type.
        foreach (var shape in Shapes)
        {
            Type declared = shape.Contract.Type;
            if (IsExported(declared))
            {
                ExportProjections(shape, InterfaceBase(declared));
            }
        }
    }

    private void AllocateProjectionNames()
    {
        // Propagate differing child contracts through wrappers, including cycles.
        var split = new HashSet<ApiShape>();
        var different = new Queue<ApiShape>(Shapes.Where(shape =>
            shape.Argument && shape.Result && !SameApiShape(shape)));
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
        foreach (var shape in Shapes)
        {
            string name = shape.Name;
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

    private bool SameApiShape(ApiShape shape)
    {
        var contract = shape.Contract;
        if (Polymorphism(contract.Type) is { } options)
        {
            if (options.DerivedTypes.Any(d => d.TypeDiscriminator is null || d.DerivedType == contract.Type))
            {
                return false;
            }
            if (contract.Type.IsAbstract)
            {
                return true; // Variant differences propagate to the union via Containers.
            }
        }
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
            if (property.IsExtensionData)
            {
                // Even a non-nullable object dictionary can return a boxed JSON null.
                if (!_types.Member(shape.Use, member, property.PropertyType, property).AllowsExtensionNull)
                {
                    return false;
                }
                continue;
            }
            var (argument, inputOptional, inputNullable) = MemberShape(shape.Use, member, property.PropertyType, property, result: false);
            var (result, outputOptional, outputNullable) = MemberShape(shape.Use, member, property.PropertyType, null, result: true);
            if (inputOptional != outputOptional || inputNullable != outputNullable)
            {
                return false;
            }
            while (!argument.Type.IsFreeFormJson() &&
                (argument.Type.IsDictionary(out _, out var element) || argument.Type.IsArrayLike(out element)))
            {
                argument = argument.Element(element);
                result = result.Element(element);
                if (argument.IsNullable != result.AllowsJsonNull(result: true))
                {
                    return false;
                }
            }
            if (argument.Type == typeof(JsonValue) || !argument.SameArguments(result))
            {
                return false;
            }
        }
        return true;
    }

    internal static bool IsOutput(JsonPropertyInfo property) =>
        property.Get is not null && property.AttributeProvider is MemberInfo member &&
        member.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition != JsonIgnoreCondition.WhenWriting;

    private JsonTypeInfo Contract(Type type) => _apiShapes.TryGetValue(type, out var shapes)
        ? shapes[0].Contract : s_inputOptions.GetTypeInfo(type);

    private Dictionary<MemberInfo, JsonPropertyInfo?>? GetMembers(Type type, bool result)
    {
        if (type.ContainsGenericParameters)
        {
            return null;
        }
        JsonTypeInfo contract = Contract(type);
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
                members.Add(member, result && !property.IsExtensionData ? null : property);
            }
        }
        return members;
    }

    internal static bool CanAssign(JsonPropertyInfo property) =>
        property.Set is not null || (property.Get is not null && property.AssociatedParameter is not null);

    internal static bool IsInput(JsonPropertyInfo property, JsonTypeInfo contract) =>
        property.IsExtensionData ? property.Get is not null && property.Set is not null :
            CanAssign(property) || CanPopulate(property, contract);

    internal static bool CanPopulate(JsonPropertyInfo property, JsonTypeInfo contract)
    {
        if (property.Get is null ||
            (property.ObjectCreationHandling ?? contract.PreferredPropertyObjectCreationHandling) != JsonObjectCreationHandling.Populate ||
            property.PropertyType.IsValueType)
        {
            return false;
        }
        JsonTypeInfo target = contract.Options.GetTypeInfo(property.PropertyType);
        if (target.Kind == JsonTypeInfoKind.Object || target.CreateObject is not null)
        {
            return true;
        }
        // An existing mutable collection does not need a creation delegate.
        Type type = target.Type;
        if (target.Kind is not (JsonTypeInfoKind.Enumerable or JsonTypeInfoKind.Dictionary) ||
            type.IsArray || type.IsImmutableCollection() ||
            (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(ReadOnlyCollection<>) ||
                type.GetGenericTypeDefinition() == typeof(ReadOnlyDictionary<,>))))
        {
            return false;
        }
        return typeof(IList).IsAssignableFrom(type) || typeof(IDictionary).IsAssignableFrom(type) ||
            type.GetInterfaces().Any(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(ICollection<>));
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

    private static JsonPropertyInfo? ExtensionData(Dictionary<MemberInfo, JsonPropertyInfo?>? members) =>
        members?.Values.FirstOrDefault(p => p?.IsExtensionData == true);

    private void ExportMembers(TypeUse owner, Dictionary<MemberInfo, JsonPropertyInfo?>? inputs, bool result)
    {
        Type type = owner.Type;
        List<string>? indexTypes = null;
        bool allowExtensionNull = false;
        var extension = ExtensionData(inputs);
        if (extension?.AttributeProvider is MemberInfo storage)
        {
            indexTypes = [JsonDataType(typeof(JsonElement), argument: false)];
            allowExtensionNull = result || _types.Member(owner, storage, extension.PropertyType, extension).AllowsExtensionNull;
            if (allowExtensionNull)
            {
                indexTypes.Add("null");
            }
        }
        IEnumerable<MemberInfo> members = inputs?.Keys ?? type.GetProperties(MemberFlags)
            .Cast<MemberInfo>().Concat(type.GetFields(MemberFlags)).Where(member => !member.IsIgnore());
        foreach (MemberInfo member in members)
        {
            if (inputs?[member]?.IsExtensionData == true)
            {
                continue;
            }
            if (member is PropertyInfo property && !property.IsAbstract())
            {
                ExportVariable(owner, property, property.PropertyType, inputs?[member], result, indexTypes);
            }
            else if (member is FieldInfo field)
            {
                ExportVariable(owner, field, field.FieldType, inputs?[member], result, indexTypes);
            }
        }
        if (indexTypes is not null)
        {
            if (IncludeComments && !allowExtensionNull && indexTypes.Contains("null"))
            {
                _writer.SOL().Comment("Only the named properties marked nullable can be null.");
            }
            _writer.SOL().Variable("[key: string]", string.Join(" | ", indexTypes.Distinct())).EOL();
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

    private TypescriptExporter ExportComments(MemberInfo member, bool optional = false, bool result = false)
    {
        if (IncludeComments)
        {
            foreach (var comment in member.Comments())
            {
                _writer.SOL().Comment(comment);
            }
            if (!optional && member.IsRequired(result))
            {
                _writer.SOL().Comment("Required");
            }
        }
        return this;
    }

    private static string PropertyKey(string name)
    {
        return name.Length > 0 && !char.IsDigit(name[0]) && name.All(c => char.IsLetterOrDigit(c) || c is '_' or '$')
            ? name
            : JsonSerializer.Serialize(name);
    }

    private (TypeUse Use, bool Optional, bool Nullable) MemberShape(
        TypeUse owner, MemberInfo member, Type type, JsonPropertyInfo? input, bool result)
    {
        var variable = _types.Member(owner, member, type, input, read: result);
        if (result)
        {
            bool nullable = variable.AllowsJsonNull(result: true);
            switch (member.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition)
            {
                case JsonIgnoreCondition.WhenWritingDefault:
                case JsonIgnoreCondition.WhenWritingNull:
                    return (variable, true, variable.CanWriteNullToken);
                case JsonIgnoreCondition.Never:
                    return (variable, false, nullable);
                default:
                    return (variable, variable.IsNullable && !member.IsRequired(result: true), nullable);
            }
        }
        bool allowsNull = variable.AllowsNull(member);
        bool optional = allowsNull && !(input?.IsRequired ?? member.IsRequired());
        // Populate can add nullable elements, but cannot replace a getter with null.
        return (variable, optional, allowsNull && (input is null || CanAssign(input)));
    }

    private void ExportVariable(TypeUse owner, MemberInfo member, Type type, JsonPropertyInfo? input, bool result, List<string>? indexTypes)
    {
        var (variable, optional, nullable) = MemberShape(owner, member, type, input, result);
        ExportComments(member, optional, result);
        _writer.SOL().Name(PropertyKey(member.PropertyName()), optional).Colon().Space();
        if (!variable.Type.IsString() || !ExportJsonVocab(member))
        {
            string name = DataType(variable, result);
            _writer.Name(name);
            // TypeScript checks named properties against the index signature too.
            // In particular, interfaces do not implicitly have a JSON indexer.
            if (indexTypes is not null && !variable.Type.IsFreeFormJson() &&
                Typescript.Types.ToPrimitive(variable.Type) is null)
            {
                indexTypes.Add(name);
            }
        }
        if (nullable)
        {
            _writer.Space().Or().Space().Append("null");
            indexTypes?.Add("null");
        }
        if (optional)
        {
            indexTypes?.Add("undefined");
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

        // Both inline and aliased declarations describe the entries at export
        // time. Only the runtime membership checks use the live vocabulary.
        if (vocabType is not null)
        {
            vocab = _declaredVocabs.Register(vocabType, snapshot: true).Vocab;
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
            string alias = VocabularyName(vocabType.Name);
            _writer.Name(alias);
            if (_emittedDeclarations.Add(alias))
            {
                _vocabExporter ??= new TypescriptVocabExporter(_writer, new VocabCollection());
                _vocabExporter.AddPending(new NamedVocab(alias, vocab));
            }
        }

        if (!vocabAttr.HasPropertyName)
        {
            vocabAttr.PropertyName = member.PropertyName();
        }

        if (vocabType is not null && vocabAttr.Enforce)
        {
            _usedVocabs ??= new VocabCollection();
            _usedVocabs.Register(vocabType);
        }

        return true;
    }

    private JsonPolymorphismOptions? Polymorphism(Type type) =>
        IncludeSubclasses && PolymorphismSettings.IncludeDiscriminator && !type.ContainsGenericParameters &&
        type.IsDefined(typeof(JsonDerivedTypeAttribute), inherit: false)
            ? Contract(type).PolymorphismOptions : null;

    // Interfaces cannot extend a union. Emit inherited members on the concrete
    // type instead, leaving the discriminator on the contract that declares it.
    private Type? InterfaceBase(Type type) =>
        type.BaseClass() is { } parent && Polymorphism(parent) is null ? parent : null;

    private bool UsesTypeNameDiscriminator(Type type)
    {
        if (!PolymorphismSettings.IncludeDiscriminator || type.IsAbstract || type.BaseClass() is null)
        {
            return false;
        }
        for (var parent = type.BaseClass(); parent is not null; parent = parent.BaseClass())
        {
            if (parent.IsDefined(typeof(JsonDerivedTypeAttribute), inherit: false))
            {
                return false;
            }
        }
        return !type.GetInterfaces().Any(i => i.IsDefined(typeof(JsonDerivedTypeAttribute), inherit: false));
    }

    private static IEnumerable<JsonDerivedType> Variants(Type type, JsonPolymorphismOptions options, bool result) =>
        options.DerivedTypes.Where(d => d.DerivedType != type && (result || d.TypeDiscriminator is not null));

    private void ExportUnion(TypeUse use, string name, JsonPolymorphismOptions options, bool result)
    {
        Type type = use.Type;
        string key = PropertyKey(options.TypeDiscriminatorPropertyName);
        if (IncludeComments && PolymorphismSettings.IncludeComment && options.DerivedTypes.Any(d => d.TypeDiscriminator is not null))
        {
            _writer.SOL().Comment("Emit the discriminator first.");
        }
        _writer.Type(name).Space().Assign().PushIndent();
        bool hasVariant = false;
        if (!type.IsAbstract)
        {
            // A concrete base accepts an untagged value even if it also registers itself.
            object? id = options.DerivedTypes.FirstOrDefault(d => d.DerivedType == type).TypeDiscriminator;
            ExportConcreteVariant(use, key, id, result, optional: !result);
            hasVariant = true;
        }
        foreach (var variant in Variants(type, options, result))
        {
            if (Polymorphism(variant.DerivedType) is not null)
            {
                // The outer contract selects the concrete type, not its own tagged union.
                ExportConcreteVariant(new TypeUse(variant.DerivedType), key, variant.TypeDiscriminator, result, optional: false);
            }
            else
            {
                _writer.EOL().SOL().Or().Space();
                if (variant.TypeDiscriminator is { } id)
                {
                    _writer.LBrace().Space().Variable(key, JsonSerializer.Serialize(id)).Space().RBrace().Append(" & ");
                }
                _writer.Name(DataType(new TypeUse(variant.DerivedType), result));
            }
            hasVariant = true;
        }
        if (!hasVariant)
        {
            // A registration without a tag can be serialized but cannot select a subtype on input.
            _writer.Space().Append("never");
        }
        _writer.PopIndent().EOS();
    }

    private void ExportConcreteVariant(TypeUse use, string key, object? id, bool result, bool optional)
    {
        var members = GetMembers(use.Type, result);
        bool optionalTag = optional || id is null;
        _writer.EOL().SOL().Or().Space().StartBlock().PushIndent();
        _writer.SOL().Variable(key, id is null ? "never" : JsonSerializer.Serialize(id), nullable: optionalTag).EOL();
        if (optionalTag && ExtensionData(members) is not null)
        {
            // Without exactOptionalPropertyTypes the tag includes undefined,
            // which is not a JSON extension value.
            _writer.PopIndent().SOL().RBrace().Append(" & ").StartBlock().PushIndent();
        }
        ExportMembers(use, members, result);
        _writer.PopIndent().SOL().RBrace();
    }

    protected virtual TypescriptExporter ExportDiscriminator(Type type)
    {
        if (!type.IsAbstract)
        {
            string discriminator = (PolymorphismSettings.DiscriminatorGenerator is not null) ?
                                    PolymorphismSettings.DiscriminatorGenerator(type) :
                                    $"'{type.Name}'";

            _writer.SOL();
            _writer.Variable("$type", discriminator);
            if (IncludeComments && PolymorphismSettings.IncludeComment)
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

    private string NullableDataType(TypeUse use, bool result) =>
        DataType(use, result) + (use.AllowsJsonNull(result) ? " | null" : "");

    private void ExportJsonAlias(string name, bool argument)
    {
        // Argument arrays stay in argument context until an object member is entered.
        string json = InterfaceName(typeof(JsonElement), result: false);
        string element = argument ? name : $"({json} | null)";
        _writer.Type(name).Space().Assign().Space()
            .Append($"string | number | boolean | {{ [key: string]: {json} | null }} | {element}[]").EOS();
    }

    private string JsonDataType(Type type, bool argument, bool result = false)
    {
        if (type == typeof(JsonValue) && !result)
        {
            return "(string | number | boolean)";
        }
        AddPending(typeof(JsonElement));
        string json = InterfaceName(typeof(JsonElement), result: false);
        if (type == typeof(JsonObject))
        {
            return $"Record<string, {json} | null>";
        }
        if (argument)
        {
            _jsonArgumentName ??= AllocateName("JsonArgument");
            return type == typeof(JsonArray) ? _jsonArgumentName + "[]" : _jsonArgumentName;
        }
        return type == typeof(JsonArray) ? $"({json} | null)[]" : json;
    }

    private string DataType(TypeUse use, bool result, bool argument = false)
    {
        Type type = use.Type;
        if (type.IsTask())
        {
            return NullableDataType(TaskResult(type, result), result);
        }
        if (type.IsFreeFormJson())
        {
            return TypeNameMapper?.Invoke(type) ?? JsonDataType(type, argument, result);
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
            return (element.AllowsJsonNull(result) && !argument ? $"({name} | null)" : name) + Typescript.Punctuation.Array;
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
            typeName = InterfaceName(use, result, useMapper: false);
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

    private string VocabularyName(string name)
    {
        // Only the TypeScript alias is disambiguated. Validation uses the original name.
        if (!_vocabNames.TryGetValue(name, out var alias))
        {
            alias = AllocateName(name);
            _vocabNames.Add(name, alias);
        }
        return alias;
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

    private string InterfaceName(Type type, bool result) => InterfaceName(new TypeUse(type), result);

    private string InterfaceName(TypeUse use, bool result, bool useMapper = true)
    {
        Type type = use.Type;
        if (useMapper && TypeNameMapper?.Invoke(type) is { } mapped)
        {
            return mapped;
        }
        if (FindShape(use) is { } shape)
        {
            return (result ? shape.ResultName : shape.InputName) ?? shape.Name;
        }
        return TypeName(type);
    }

    private static TypeUse TaskResult(Type type, bool result)
    {
        if (!result)
        {
            throw new SchemaException(SchemaException.ErrorCode.UnsupportedType,
                $"Cannot generate a JSON input schema for {type}. Tasks are supported as return types only. Supply a hand-authored schema.");
        }
        return new TypeUse(type.GetGenericType() ?? typeof(void));
    }

    private static TypeUse Unwrap(TypeUse use, bool result = false)
    {
        while (true)
        {
            Type collection = use.Type;
            if (collection.IsTask())
            {
                use = TaskResult(collection, result);
                continue;
            }
            if (collection.IsFreeFormJson() ||
                !(collection.IsDictionary(out _, out var element) || collection.IsArrayLike(out element)))
            {
                return use;
            }
            use = use.Element(element);
            if (use.Type == collection)
            {
                throw new SchemaException($"Cannot unwrap a self-referential collection of type {collection}.");
            }
        }
    }

    protected override bool ShouldExport(Type type, out Type typeToExport)
    {
        var use = Unwrap(new TypeUse(type));
        type = use.Type;
        typeToExport = type;
        return !type.IsPrimitive &&
               !(type.IsValueType && use.IsNullable) &&
               !_nonExportTypes.Contains(type);
    }
}
