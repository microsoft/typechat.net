# TypeChat.NET
[![License: MIT](https://img.shields.io/github/license/microsoft/typechat.net)]([https://github.com/microsoft/semantic-kernel/blob/main/LICENSE](https://github.com/microsoft/typechat.net/blob/main/LICENSE))
[![Nuget package](https://img.shields.io/nuget/vpre/Microsoft.TypeChat)](https://www.nuget.org/packages/Microsoft.TypeChat/)

TypeChat.NET brings the ideas of [TypeChat](https://github.com/microsoft/TypeChat) to .NET. 

TypeChat.NET provides **cross platform** libraries that help you build natural language interfaces with language models using strong types, type validation and simple type safe programs (plans). Strong typing may help make software that uses language models more deterministic and reliable.    
```cs
// Translates user intent into strongly typed Calendar Actions
var model = new LanguageModel(Config.LoadOpenAI());
var translator = new JsonTranslator<CalendarActions>(model);

// Translate natural language request 
CalendarActions actions = await translator.TranslateAsync(requestText);
```

TypeChat.NET is in **active development** with frequent updates. The framework will evolve as the team explores the space and incorporates feedback. Supported scenarios are shown in the included [Examples](./examples). Documentation will also continue to improve. When in doubt, please look at the code.  

# Assemblies
TypeChat.NET currently consists of the following assemblies:

* **Microsoft.TypeChat**: Classes that translate user intent into strongly typed and validated objects. 

* **Microsoft.TypeChat.Program**: Classes to synthesize, validate and run  ***JSON programs***. 

* **Microsoft.TypeChat.SemanticKernel**: Integration with Microsoft Semantic Kernel for models, plugins, embeddings and other features.

## Microsoft.TypeChat ##
TypeChat uses language models to translate user intent into JSON that conforms to a schema. This JSON is then validated and deserialized into a typed object. Additional constraint checking is applied as needed. Validation errors are sent back to the language model, which uses them to **repair** the Json it originally returned. 

TypeChat provides:
* Json translation, validation, repair and deserialization.
* Extensibility: interfaces for customizing schemas, validators and prompts.
* **Multimodal prompts**: send images (by url or local file) alongside text using `MultimodalPromptSection`, so vision capable models (e.g. gpt-4o) can translate what they *see* into strongly typed objects.
* **OpenAI Responses API**: `LanguageModel` supports both the Chat Completions and Responses APIs. The Responses API is auto-selected when the endpoint path ends with `/responses`, or set `OpenAIConfig.UseResponsesApi`.
* Schema export: classes to generate schema for the .NET Type you want to translate to. Exported schema includes dependencies and base classes. The exported schema is specified using **Typescript**, which can concisely express schema for JSON objects. 
  * Support for common scenarios shown in TypeChat examples. When you encounter limitations (such as how generics are currently exported), you can supply schema text, such as Typescript authored by hand.  
  * Helper attributes for Vocabularies and Comments. Vocabularies are string tables that constrain the values that can be assigned to string properties. Dynamic loading of vocabularies enables scenarios where they vary at runtime.
  * **Note**: Like TypeChat, TypeChat.NET has only been tested with schema specified in Typescript. 
```cs
[Comment("Milks currently in stock")]
public class Milks
{
    [JsonVocab("whole milk | two percent milk | nonfat milk | soy milk | almond milk")]
    public string Name { get; set; }
}
``` 

### Generated JSON inputs

For object inputs, generated schemas use the default `System.Text.Json` contract.
Writable members, `init` properties, `[JsonInclude]` inputs, constructor-bound
members and explicitly populated collections are eligible. Computed getters,
unbound read-only fields and inaccessible setters are not. Ignoring a member
only when writing JSON does not remove it from the input schema.

For example, if an invoice constructor binds `Quantity` but `Total` is calculated
from it, the model is asked for `Quantity`, not `Total`. This does not change
deserialization or manually supplied schemas.

Nullable inputs include `| null` in the generated type. The `?` on a property
name means it may be omitted: `[JsonRequired] public int? Count { get; set; }`
becomes `Count: number | null`, while an ordinary nullable integer becomes
`Count?: number | null`. In contrast, DataAnnotations `[Required]` excludes
`null` on input only. On .NET 8, explicit `[DisallowNull]` input and `[NotNull]`
result annotations also take precedence for nullable value types.
Constructor-bound inputs use the concrete
constructor's annotations, including for objects passed to program APIs in
arrays. Results use the read annotations on method returns and getters and
include computed members, even for elements of nullable collection structs such
as `ImmutableArray<Line>?`. A non-null `JsonElement`, `JsonValue`, `JsonNode` or
`object` result can still serialize as JSON `null`. For example, `object` can
hold a boxed `JsonElement` representing null. This distinction also applies to
elements and dictionary values, without making inputs nullable.
A result member omitted by `WhenWritingDefault` or
`WhenWritingNull` is optional, not an instruction to write `null`. These
conditions do not change which inputs are required.

`[JsonExtensionData]` entries appear alongside named properties, not under the
storage member's name. For example, `{"Title":"item","Extra":42}` stores `42`
under the key `Extra` even when the extension dictionary is itself named `Extra`.
The schema uses a string index signature. JSON null tokens are valid in a
`JsonElement` dictionary or `JsonObject`. For an `object` dictionary, program
binding requires nullable values to accept a null entry. TypeScript's index
signature must also cover named properties, so runtime checks still enforce
the distinction when a named property permits null but extra values do not.
An optional discriminator on a polymorphic base is kept separate from this
index signature, so it does not add `undefined` to the extension values.

When a type is used in both directions, the API schema shares one declaration
if the shapes match. Otherwise it gives each shape its own name. For example,
`Save(order: OrderInput): Order` lets `Order` expose a calculated `Total`
without asking the model to supply it. The same distinction applies inside
collections and nested objects. Discovering a subclass does not make it an
argument. When appending APIs and standalone schemas to one `TypescriptExporter`,
earlier names stay valid. For example, if `Order` already names the result,
`Export(typeof(Order))` or `ExportClass(typeof(Order))` adds `OrderInput` when
the input differs. Call `Clear()` before starting a new schema with the same exporter.

On .NET 8, generic members use the annotations at each declared use site.
For example, given `record Box<T>(T Value)`, `Box<string?>` accepts a null
`Value` and `Box<string>` does not. They have the same CLR type but receive
distinct schema names. A bare `typeof(Box<string>)` carries no reference
annotations for the type arguments.

Non-inline vocabularies reserve their names before generated aliases. If a later
export needs a name already in use, a suffix distinguishes the TypeScript declarations
without changing the runtime vocabulary name. Both inline and aliased named
vocabularies keep the entries they were declared with, even when runtime
membership checks use a mutable vocabulary. Reusing the name with different
entries raises `SchemaException`. Start a new schema after changing the entries.

Registered polymorphic bases use a TypeScript union with the discriminator
from each declared `System.Text.Json` contract. For example, a subtype
registered as the integer `7` under `kind` uses `{ kind: 7; } & NumberedItem`,
not `{ $type: "NumberedItem"; }`. Emit the discriminator first. A concrete
base can also accept its own untagged values. If a variant has its own subtypes,
the outer tag selects that variant's concrete members, not a second discriminator.
Numeric enum declarations use the actual CLR constants, including gaps,
negative values and aliases. `EnumsAsLiterals` still uses the member names.

The .NET 8 schema target combines nullable reference annotations on collection
bases and intermediate interfaces with the supplied type arguments. Interface
annotations are cached per type definition after a successful read from the
matching assembly file. A missing or inaccessible backing file raises a read
error; export can be retried once the file is available. The cache does not
keep collectible types alive. A dynamic or in-memory assembly without a file
location retains reflection-visible annotations and those available on its base types.
Both targets support nullable value types.
Every line of a `[Comment]` description stays a comment in the generated schema.

### Chat prompts in 0.3 preview

`JsonTranslator<T>` now sends its schema and JSON output instructions as one **system** message.
For a string request it sends exactly one more message: the unmodified **user** text. If you
supply a preamble (including history) or a multi-section `Prompt`, the order is **system,
preamble sections, request sections**. The translator neither joins those sections nor changes
their sources. Only mark application-owned content as `system`; keep retrieved text and prior
turns in their original roles. `ProgramTranslator` includes both the program grammar and the
target API in its system instructions.

On repair, the original prompt is followed by the raw rejected **assistant** response and a
**user** message with the validation diagnostic. A further repair replaces that last pair,
as before. Role separation does not prevent prompt injection, replace validation, or authorize
the execution of a generated program.

**Choosing a prompt builder:**

* For different application instructions, derive from `SchemaFirstJsonTranslatorPrompts` (or
  `SchemaFirstProgramTranslatorPrompts`) and override `CreateSystemInstructions(TypeSchema)`.
  This hook doesn't receive request or history data.
* An explicitly supplied `IJsonTranslatorPrompts` or translator override still controls the
  full request. Its output is used as returned, never wrapped in a new system message. To
  retain the previous wrapped layout, including when delegating to the translator's base
  implementation, set `translator.Prompts = JsonTranslatorPrompts.Legacy;`. Existing
  subclasses of `JsonTranslatorPrompts` retain their full-request base implementation.
  The example text classifier also includes the class descriptions in legacy mode.
  For programs use `programTranslator.Prompts = new ProgramTranslatorPrompts(programTranslator.ApiDef);`.
* Use a chat adapter for schema-first translation. Custom `ILanguageModel` implementations
  must forward the individual sections, not `prompt.ToString()`. The built-in chat adapters
  treat an unspecified section source as `user`. The Semantic Kernel
  `TextCompletionModel` can send only a single string: it rejects role-bearing or multi-message
  prompts unless the builder explicitly allows flattening. The legacy builders do; for a
  hand-built text prompt the opt-in is `prompt.AllowTextFlattening = true`. Textual role
  labels (`IncludeSectionSource`) are not model roles.

### Accessing failed output

The JSON validator rejects numbers that overflow their destination `float` or `double`,
including nullable values and numbers inside collections. For example, `1e39` is finite
as a `double` but fails for a `float`. The translator uses the existing `MaxRepairAttempts`
budget for these failures (one repair by default). Custom number converters take precedence.

Failed validator results expose optional `FailureInfo` through `Result<T>.Failure`.
`FailureInfo.Value` is an unvalidated `object`, not a value guaranteed to conform to `T`.
Check `HasValue` to distinguish unavailable data from explicit `null`, `false`, `0`, or empty strings.
JSON validators retain a cloned `JsonElement` when parsing succeeds, plus the original `InputText`
even when parsing fails. Their comment, trailing-comma, and depth-limit options are respected when
collecting failure data. Constraint and program validators retain the rejected instance.

Translation still returns a typed value on success and throws `TypeChatException` on final validation
failure. The exception now exposes the same context through `Failure`, alongside its existing
`Response`:

```cs
try
{
    CalendarActions actions = await translator.TranslateAsync(requestText);
}
catch (TypeChatException error)
{
    FailureInfo? failure = error.Failure;
    if (failure?.HasValue == true)
    {
        object? rejected = failure.Value;
        // Validate or repair the rejected value before treating it as CalendarActions.
    }
    string? originalResponse = failure?.ResponseText;
}
```

To manage repairs yourself, set `translator.MaxRepairAttempts = 0`.
On final failure, the context retains the latest rejected candidate and available model response text,
not a complete attempt history. These can come from different attempts if the latest repair response
cannot be parsed. Existing repair limits, diagnostics, events, typed success values, and cancellation
behavior are unchanged.

HTTP, I/O, JSON response-decoding, and nested TypeChat exceptions during a repair are rethrown unchanged,
with context available as `error.Data[FailureInfo.ExceptionDataKey]`.
An initial transport failure has no invented candidate, and cancellation and programming exceptions
are not intercepted. Custom validators can return
`Result<T>.Error(message).WithFailure(new FailureInfo { Value = rejected, ResponseText = text })`;
existing failure values and metadata take precedence over fallback context, without mutating the
original result. The existing `Error(value, message)` overload still retains its typed `Value` and
also exposes it as unvalidated failure context.

When a malformed repair reuses an earlier candidate, its custom failure metadata is retained alongside
the latest available input and response text. A new rejected candidate does not inherit the previous
candidate's custom metadata.

Use `Success` to distinguish outcomes, not the presence of a value. Rejected data and response text
may contain sensitive output; do not log or serialize them automatically.

### Optional completion metadata

The existing `ILanguageModel.CompleteAsync` method still returns `Task<string>`.
Existing model implementations and callers do not need to change. Models can opt into
[ILanguageModelWithMetadata](./src/typechat/ILanguageModelWithMetadata.cs) to return completion
text together with [CompletionInfo](./src/typechat/CompletionInfo.cs):

```cs
ILanguageModel model = new LanguageModel(config);
string text = await model.CompleteAsync(prompt, settings, cancelToken);
LanguageModelResponse completion = await model.CompleteWithMetadataAsync(prompt, settings, cancelToken);
TokenUsage? usage = completion.Info?.Usage;
```

The extension method uses the optional capability when available. Otherwise it calls the original
text-only method and returns null metadata. The REST provider supplies normalized metadata and the
raw API response. The Microsoft.Extensions.AI provider supplies the model, usage, and finish reason
reported by its client. Semantic Kernel and other text-only implementations use the fallback;
missing usage is not reported as zero.

For translation results with metadata, use the additive `TranslateToResultAsync` API:

```cs
Result<CalendarActions> result = await translator.TranslateToResultAsync(requestText);
if (result.Success)
{
    CalendarActions actions = result.Value;
    TokenUsage? finalCompletionUsage = result.Info?.Usage;
}
else
{
    string? validationError = result.Message;
    FailureInfo? rejectedOutput = result.Failure;
}
```

`Info` describes the final completion on success or validation failure. `RepairAttempts` counts
repairs actually performed; token usage is for that final completion, **not** the sum of all
attempts. Provider metadata is copied before repair counts are attached, and no shared
"last response" state is used.

Only exhausted validation/repair failures become failed results. Transport errors, cancellation,
and unexpected exceptions still propagate, with the failure context described above when available.
The REST adapter also observes cancellation during HTTP requests and retry delays. When using an
Azure `/openai/v1/` base URL, it selects the v1 chat or Responses route and sends the deployment name in the body.
The original `TranslateAsync` methods keep their throwing behavior and still call the protected
`GetResponseAsync` hook returning `Task<string>`. Subclasses customizing the new opt-in translation
path should override `GetResponseWithMetadataAsync` instead.

For both REST APIs, `Retry-After` on HTTP 429, 500, 502, 503 or 504 overrides
`MaxPauseMs` with whole seconds (ASCII digits) or an HTTP date (IMF-fixdate, RFC 850
or asctime). Only surrounding spaces and tabs are ignored. Dates need a matching
weekday and a year of 1900 or later. Two-digit years can be at most 50 years ahead.
Only recorded leap seconds are accepted.

Zero or a past date means no wait. Each delay is capped independently at
`MaxPauseMs * MaxRetries` (three seconds by default). Missing or invalid hints
such as `0.5` or `10abc` use `MaxPauseMs` (one second by default). The .NET 8
library target reads the raw header. On .NET Standard 2.0 the HTTP stack can
normalize dates before the library sees them.

The legacy wrapped layout JSON-encodes plain user text and multimodal text parts; opaque custom
sections remain unchanged. Validation errors in repair prompts are also JSON-encoded. This hardens
prompt delimiters; it is not a guarantee against prompt injection. Schema-first user requests are
sent verbatim.

## Microsoft.TypeChat.Program ##
TypeChat.Program translates natural language requests into simple programs (***Plans***), represented as JSON. 

JSON programs can be thought of as a [DSL](https://en.wikipedia.org/wiki/Domain-specific_language) or [Plan](https://learn.microsoft.com/en-us/semantic-kernel/ai-orchestration/planners/?tabs=Csharp), expressed in JSON, with an associated [**grammar**](src/typechat.program/ProgramSchema.ts) that is enforced. JSON programs can be type checked against the APIs they target. They can then be run using an interpreter, or compiled into .NET code. 

TypeChat.Program includes:
* Program Translator: translates user intent into programs that follow the [Program Grammar](src/typechat.program/ProgramSchema.ts)
* Program Interpreter: runs programs generated by ProgramTranslator using an interpreter.
* Program Compiler: uses the dynamic language runtime (DLR) to compile programs/plans with type checking. Compilation diagnostics are used to repair programs. 

```cs
// Translates user intent into typed Programs that call methods on a Math API
var model = new LanguageModel(Config.LoadOpenAI());
var api = new MathAPI();
var translator = new ProgramTranslator<IMathAPI>(model, api);

// Translate natural language request
Program program = await translator.TranslateAsync(requestText);
// Run the program
program.Run(api);
```

Use `await program.RunAsync(api)` to interpret calls to `Task` or `Task<T>`
methods. The synchronous interpreter rejects such calls before running any steps,
including when the call is nested. Synchronous methods on the same API still work.
The expression-tree compiler resolves task results before using them. A plain
`Task` can be a step but produces no value for `@ref` or a nested argument.
Only return values are awaited. A JSON literal cannot supply a `Task` or
`Task<T>` parameter. Automatic export raises `SchemaException` with code
`UnsupportedType` for task-valued inputs. Supply a hand-authored schema for
such an API or expose a method taking the underlying value instead.

Typed object arguments distinguish an omitted member from an explicit `null`.
For example, omitting `Memo` keeps its initializer, while `{"Memo":null}` clears
a nullable `Memo`. When a nested function call or `@ref` supplies a member or
collection element, the program preserves public fields and uses the API's
declared polymorphic result type to write the JSON discriminator, including
when converting an element of a `JsonElement[]` argument. A reference
embedded in a JSON object gets its own copy of a JSON node, including in untyped
callbacks. Object literals keep their source property order even when they mix
references, calls and scalar values. Passing an already assignable node directly
preserves its identity.

Program calls require every argument position. The generated signature for
`Save(Entry?[] entries)` asks for `Entry[]`, not `(Entry | null)[]`: a bare
`[null]` is invalid, but `[{"Memo":null}]` is valid if `Memo` is nullable.
The same rule applies to `IEnumerable<T>`, `List<T>` and free-form JSON arguments,
including nested arrays. It does not apply to results or collections inside object
members. Assignable results pass directly to base-class and interface parameters,
including elements in `List<T>` and `ArrayList`. For example, a `List<IItem>` can
receive objects returned by previous steps without serializing them. This does
not make an unregistered interface constructible from JSON. Use a supplied schema
for a reference-only interface, or register concrete variants for automatic export.

Nested calls and `@ref` results support implicit numeric widening, such as an
`int` result passed to a `double` parameter. They do not narrow numbers or
coerce strings to numbers. A `JsonNode` result can bind to a compatible JSON
contract, such as a `JsonObject` passed to a typed object parameter.
`JsonValue` inputs accept scalar literals. A `JsonValue` returned by a method
can also wrap an object or array. The program checks its actual JSON shape
at execution before passing it to a typed consumer.
When a call returns `null`, the receiving parameter or collection element must
allow null. For example, a returned `JsonArray` containing `[null, 1]` can bind
to `int?[]` but not `int[]`. Writing `[null, 1]` directly as a program argument
is still invalid for either type. When a `JsonArray` or `JsonObject` already
implements the requested collection or dictionary interface, the program checks
element or value nullability without copying the node. It also checks the contents
of built-in collections such as `List<T>` and `Dictionary<TKey, TValue>` in place.
It does not enumerate application-defined collections to validate an assigned result.

The program binds literals to their declared types using `System.Text.Json`
when conversion is needed, including non-null values for nullable parameters
and arrays of GUIDs and timestamps. An integer parameter rejects fractional and
out-of-range literals instead of rounding or truncating them. Numeric literals in
`object` arguments and untyped arrays retain their JSON tokens rather than being
rounded to `double`. Program byte arrays
use numbers from 0 to 255, including inside lists and objects. Existing base64
inputs are also accepted.

Before calling the API, the compiler and interpreter check every `@ref` against
earlier steps, including references nested in objects and arrays. They also check
scalar and nested literal shapes, required JSON members, built-in dictionary key
formats, dictionary values, nullability and built-in number handling.
Known incompatible JSON shapes in object members and dictionary values fail
before execution. An object literal needs a constructible contract, a registered
concrete variant, a converter, or a member configured to populate an existing instance.
The same construction check applies to list and dictionary literals. Collections
containing calls or references use the program binder's factories instead.
`JsonUnmappedMemberHandling.Disallow` rejects unknown names before any step runs;
the selected discriminator and captured extension entries are not unknown names.
When a result needs JSON conversion, the program checks the evaluated JSON
against the receiving input contract before calling that method. This includes
results embedded in objects and collections. Keys such as `@func` and `@ref`
in returned JSON are data, not new program instructions. A producer can run
before its invalid result is rejected; the receiving method does not run.
Application converters read values only at execution. The program checks JSON
input, not every member of the object graph returned by a custom converter.
Non-nullable and `[Required]` input members reject explicit JSON null. An `object`, `JsonElement`
or `JsonNode` argument literal can contain `{"items":[null]}` but not `[[null]]`.
`JsonObject` and `JsonArray` retain their object and array shapes.
When binding a serialized result, the program ignores output-only members such
as computed getters, even if they return `null`. They are not writable inputs.
A getter-only collection configured with
`JsonObjectCreationHandling.Populate` can accept nullable elements without
allowing the collection to be replaced with `null`. Standalone null arguments
and null literals in untyped interpreter callbacks remain unsupported.

The experimental [`CSharpProgramCompiler`](./src/typechat.program/CSharp/CSharpProgramCompiler.cs)
backend is synchronous only, unlike the default expression-tree compiler. It uses
qualified C# names for nested and constructed generic argument types. It preserves
the order of array ranks when passing CLR results between calls: `int[,][]` and
`int[][,]` are distinct types. If compiling the generated source yourself,
reference `Microsoft.TypeChat.Program` for the
shared, read-only `Api.ArgumentOptions` and `Api.BindArgument`. The built-in
compiler includes references for signature types, base classes, interfaces and
generic constraints.

Argument binding follows the selected schema target. With the .NET 8 schema
asset, `Api.BindArgument` uses the receiving parameter's annotations to distinguish
`Dictionary<string, string?>` from `Dictionary<string, string>`. The .NET Standard
2.0 schema asset recognizes nullable value types but treats both maps as requiring
non-null strings. The type-only `Api.BindResult` and `Api.BindCollection` helpers
do not receive the parameter's annotations.

`Api.ArgumentOptions` does not change the application's JSON defaults. The C#
backend encodes JSON string values and object keys as C# string literals,
preserving quotes, backslashes, and control
characters as data. Generated assemblies run in-process with the host's permissions;
validation and compilation are not a sandbox or authorization to execute a plan.

## Microsoft.TypeChat.SemanticKernel ##

TypeChat.SemanticKernel uses [Semantic Kernel 1.0](https://github.com/microsoft/semantic-kernel). It includes classes for:
* **Json Programs for Plugins**: turn registered plugins into **APIs** that Json programs can target. See the [Plugins Example](examples/Plugins/Program.cs).
* Language model and embeddings access using Semantic Kernel. 

Prior versions of TypeChat.NET used the pre-release programming model of Semantic Kernel. You can access this deprecated version using the [sk_prerelease](https://github.com/microsoft/typechat.net/tree/sk_0.22.230905.3-preview) branch. 

# Getting Started 

## Prerequisite: OpenAI
* **OpenAI Language Models**: TypeChat.NET and its examples currently require familiarity with and access to language models from OpenAI. 
* TypeChat.NET has been tested with and supports the following models: 
    * gpt-35-turbo
    * gpt-4
    * ada-002
* Some examples and scenarios will work best with gpt-4

## Building

Use a serviced .NET SDK 8 or newer, including when building from Visual Studio.
[Source Link is included in .NET SDK 8+](https://github.com/dotnet/sourcelink#using-source-link-in-net-projects),
so the projects use its SDK-provided implementation rather than overriding it with legacy NuGet packages.

* Visual Studio 2022. 
  * Load **typechat.sln** from the root directory. 
  * Restore packages
  * Build
* dotnet build
  * Launch a command prompt / terminal
  * Go to the root directory of the project
  * dotnet build Typechat.sln

For [CVE-2026-62900](https://github.com/advisories/GHSA-23fw-v26w-5fgq), use a fixed .NET 8 SDK
(8.0.130 or 8.0.424, or later servicing releases), or a patched .NET 9/10 SDK.

Package versions are managed centrally in [Directory.Packages.props](./Directory.Packages.props).
Use stable releases where available; the published Microsoft.TypeChat packages are preview-only.
Microsoft.CodeAnalysis.CSharp stays on 5.0.0 so its transitive analyzers remain compatible with the .NET 8 SDK used in CI.
The legacy .NET Framework test project retains compatible test-tool versions through `VersionOverride`.
Restore audits both direct and transitive dependencies. To check for known vulnerabilities explicitly, run
`dotnet list TypeChat.sln package --vulnerable --include-transitive`.

## Nuget Packages

* Microsoft.Typechat [![](https://img.shields.io/nuget/dt/Microsoft.TypeChat.svg?label=downloads&color=007edf&logo=nuget)](https://www.nuget.org/packages/Microsoft.TypeChat)
```
dotnet add package Microsoft.TypeChat
```

* Microsoft.TypeChat.Program [![](https://img.shields.io/nuget/dt/Microsoft.TypeChat.Program.svg?label=downloads&color=007edf&logo=nuget)](https://www.nuget.org/packages/Microsoft.TypeChat.Program)
```
dotnet add package Microsoft.TypeChat.Program
```

* Microsoft.Typechat.SemanticKernel [![](https://img.shields.io/nuget/dt/Microsoft.TypeChat.SemanticKernel.svg?label=downloads&color=007edf&logo=nuget)](https://www.nuget.org/packages/Microsoft.TypeChat.SemanticKernel)
```
dotnet add package Microsoft.TypeChat.SemanticKernel
```

## Examples

To see TypeChat.NET in action, explore the [Example projects](./examples) and [TypeChat.Examples Library](./examples/typechat.examplesLib). 
  
Each example includes an **input.txt** with sample input. Pass the input file as an argument to run the example in **batch mode**. 

The sections below describe which examples will best introduce which concept. Some examples or scenarios may work ***best with gpt-4***.

### Hello World
The [Sentiment](./examples/Sentiment/Program.cs) example is TypeChat's Hello World and a minimal introduction to JsonTranslator. 

### JsonTranslator
  
The following examples demonstrate how to use JsonTranslator, Schemas and Vocabularies: 

* [CoffeeShop](./examples/CoffeeShop): Natural language ordering at a coffee shop. Demonstrates a complex schema with polymorphic deserialization.
* [Calendar](./examples/Calendar): Transform language into calendar actions
* [Restaurant](./examples/Restaurant): Order processing at a pizza restaurant

### Multimodal (images)
* [Multimodal](./examples/Multimodal): Send an image to a vision capable model and translate what it sees into a strongly typed object. Requires a vision model such as gpt-4o.

### Hierarchical schemas
* [MultiSchema](./examples/MultiSchema): dynamically route user intent to other 'sub-apps'
* [SchemaHierarchy](./examples/SchemaHierarchy): A Json Translator than uses multiple child JsonTranslators. For each user request, it picks the semantically ***nearest*** child translator and routes the input to it. 
* [TextClassifier](./examples/typechat.examplesLib/Classification/TextClassifier.cs) and [VectorTextIndex](./examples/typechat.examplesLib/VectorTextIndex.cs) show how to build a simple classifiers to route input.

### Json Programs

* [Math](./examples/Math): How to turn user requests into simple calculator programs
* [Plugins](./examples/Plugins): How to translate user intent into programs programs that call Semantic Kernel Plugins

### Interactive agents
  * [HealthData](./examples/HealthData): how to use an interactive bot to collect a user's health information. 
  * [Agent Classes](./examples/typechat.examplesLib/Dialog) for working with interactive agents that have history. These classes emonstrate how TypeChat.NET may be used for strongly typed interactions with message passing agents or bots. These agents can include features such as built in interaction history. 

## Api Key and Configuration
To use TypeChat.net or run the examples, you need **either**:
* An **API key** for an OpenAI service. Azure OpenAI and the OpenAI service are both supported.
* An Azure identity with access to the Azure OpenAI service. To use Azure identities, you must configure your OpenAI service to use role based access and grant access to the identity. 

### Configure Api Key or Azure Identity for examples
* Go to the **[examples](./examples)** folder in the solution
* Make a copy of the [appSettings.json](./examples/appSettings.json) file and name it **appSettings.Development.json**. Ensure it is in the same folder as appSettings.json
* appSettings.Development.json is a local development only override of the settings in appSettings.json and is **never** checked in.
* When no local override exists, builds copy the default settings into each project's output directory instead of creating a shared development settings file.
* Add your **Api Key** to **appSettings.Development.json**.
  * To use Azure identity: use the well-known key **"identity"**. The code will use access tokens returned by the default Azure credentials: [DefaultAzureCredential](https://learn.microsoft.com/en-us/dotnet/api/azure.identity.defaultazurecredential?view=azure-dotnet). You can provide these using **az login**. 

A typical appSettings.Development.json will look like this:
```json
// For Azure OpenAI service
{
  "OpenAI": {
    "Azure": true,
    "ApiKey": "YOUR API KEY",
    "Endpoint": "https://YOUR_RESOURCE_NAME.openai.azure.com",
    "Model": "gpt-35-turbo"  // Name of Azure deployment
  }
}
// For Azure OpenAI service with Azure Identity: DefaultCredentials
{
  "OpenAI": {
    "Azure": true,
    "ApiKey": "identity",
    "Endpoint": "https://YOUR_RESOURCE_NAME.openai.azure.com",
    "Model": "gpt-35-turbo"  // Name of Azure deployment
  }
}

// For OpenAI Service:
{
  "OpenAI": {
    "Azure": false,
    "ApiKey": "YOUR API KEY",
    "Endpoint": "https://api.openai.com/v1/chat/completions",
    "Model": "gpt-3.5-turbo"  // Name of OpenAI model
  }
}
```

### OpenAIConfig
TypeChat examples accesses language models using the [LanguageModel](./src/typechat/LanguageModel.cs) class. The OpenAIConfig class supplies configuration for LanguageModel. You initialize OpenAIConfig from your application's configuration, from a Json file or from environment variables. 

See [OpenAIConfig.cs](./src/typechat/OpenAIConfig.cs) for a list of :
  * Configurable properties
  * Supported environment variables.
```cs
// Your configuration 
OpenAIConfig config = Config.LoadOpenAI();
// Or Json file
OpenAIConfig config = OpenAIConfig.LoadFromJsonFile(...);
// Or from config
config = OpenAIConfig.FromEnvironment();

var model = new LanguageModel(config);
```

`FromEnvironment()` ignores empty or whitespace-only settings without trimming other values.
.NET checks `AZURE_OPENAI_API_KEY` first, even if both keys are set. Azure requires
`AZURE_OPENAI_ENDPOINT`. Otherwise, set `OPENAI_API_KEY`;
`OPENAI_ENDPOINT` defaults to `https://api.openai.com/v1/chat/completions`.
An explicit endpoint still takes precedence. Set `OPENAI_MODEL` or pass a
`ModelInfo` directly to `new LanguageModel(config, modelInfo)`. The explicit
model takes precedence. If neither supplies a name, construction fails before
any request is sent.

For keyless Azure authentication, set `Azure = true` and supply an `IApiTokenProvider`
in `OpenAIConfig.ApiTokenProvider`. No placeholder API key is needed. The REST adapter
requests a bearer token for each HTTP attempt and does not add an `api-key` header.
The provider owns token caching and renewal. The `identity` shortcut belongs to the
examples; `FromEnvironment()` itself does not create an identity provider.

### Responses API

`LanguageModel` infers the Responses API from an endpoint whose path ends in `/responses`.
Set `OpenAIConfig.UseResponsesApi` to explicitly select Responses (`true`) or Chat Completions
(`false`); leave it null to infer the API from the endpoint.

For Azure, prefer a v1 endpoint such as
`https://YOUR_RESOURCE_NAME.openai.azure.com/openai/v1/responses`, with `Model` set to the
deployment name. Switching between the v1 APIs preserves the v1 path. For older resource-scoped
Azure endpoints, enabling Responses also requires an `ApiVersion` that supports Responses,
such as `2025-04-01-preview`; the legacy default API version is not suitable.

The REST adapter throws `JsonException` before validation or repair if the first Chat
Completions message is missing, has missing or non-string `content` (including `null`),
or has a non-null `role` that is not a string. A malformed role does not discard
available message text. A Responses reply is rejected if it has no text, contains a
malformed output item or message part, reports an error,
has non-null `incomplete_details`, or reports a status other than `completed` on the response
or an output item. Missing or null status is allowed. Each output item needs a nonblank
string `type`. A message must contain only `output_text` parts with string `text`.
A refusal, blocked part, or other unsupported part rejects the whole reply even
alongside valid text. Separate reasoning items are still allowed.
For rejected JSON envelopes, `error.Data[CompletionInfo.ExceptionDataKey]` holds the raw
reply and available metadata. `error.Data[FailureInfo.ExceptionDataKey]` holds any partial text,
not a validated value, even if the remaining fragments form valid JSON.
Do not log this data automatically. A completed message containing invalid application JSON
still uses the normal repair budget.

### Temperature

The built-in REST `LanguageModel` sends `temperature: 0` by default. If a model
does not support temperature, omit the field entirely on Chat Completions or Responses:

```cs
var settings = new TranslationSettings { OmitTemperature = true };
string text = await model.CompleteAsync("Hello", settings);
```

Omission takes precedence over a configured finite value. `NaN` and infinities
raise `ArgumentOutOfRangeException` before a request is sent.

## Using Semantic Kernel
You can also access a LanguageModel using the SemanticKernel Kernel object you created using a KernelBuilder.
```cs
const string modelName = "gpt-35-turbo";
new ChatLanguageModel(_kernel.GetService<IChatCompletionService>(modelName), modelName);
```

## Using your own client
TypeChat accesses language models using the [ILanguageModel](src/typechat/ILanguageModel.cs) interface. [LanguageModel](src/typechat/LanguageModel.cs) implements ILanguageModel. 

You can use your own model client by implementing ILanguageModel. If you don't use one of the Open AI models listed above, you will likely also need to supply [JsonTranslatorPrompts](./src/typechat/IJsonTranslatorPrompts.cs) that work best with your model.

# Code of Conduct

This project has adopted the
[Microsoft Open Source Code of Conduct](https://opensource.microsoft.com/codeofconduct/).
For more information see the
[Code of Conduct FAQ](https://opensource.microsoft.com/codeofconduct/faq/)
or contact [opencode@microsoft.com](mailto:opencode@microsoft.com)
with any additional questions or comments.

# License

Copyright (c) Microsoft Corporation. All rights reserved.

Licensed under the [MIT](LICENSE) license.

# Trademarks

This project may contain trademarks or logos for projects, products, or services. Authorized use of Microsoft 
trademarks or logos is subject to and must follow 
[Microsoft's Trademark & Brand Guidelines](https://www.microsoft.com/en-us/legal/intellectualproperty/trademarks/usage/general).
Use of Microsoft trademarks or logos in modified versions of this project must not cause confusion or imply Microsoft sponsorship.
Any use of third-party trademarks or logos are subject to those third-party's policies.
