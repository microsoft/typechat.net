// Copyright (c) Microsoft. All rights reserved.

namespace Microsoft.TypeChat.CSharp;

/// <summary>
/// A unique set of references for an assembly
/// </summary>
public class AssemblyReferences : HashSet<string>
{
    private readonly HashSet<Type> _signatureTypes = new();

    public AssemblyReferences() { }

    /// <summary>
    /// Automatically adds references to standard .NET assemblies
    /// </summary>
    public void AddStandard()
    {
        Add(
            typeof(Api),
            typeof(object),
            typeof(JsonSerializer),
            typeof(System.Runtime.CompilerServices.DynamicAttribute)
        );
        string runtimeDir = CSharpProgramCompiler.GetRuntimeLocation();
        Add(runtimeDir, "netstandard.dll");
        Add(runtimeDir, "System.Runtime.dll");
        Add(runtimeDir, "System.Collections.dll");
        Add(runtimeDir, "System.Threading.dll");
        Add(runtimeDir, "System.Threading.Tasks.dll");
    }

    internal void AddSignatureType(Type type)
    {
        // Self-referential constraints such as IComparable<T> form cycles.
        if (!_signatureTypes.Add(type))
        {
            return;
        }
        if (type.HasElementType)
        {
            AddSignatureType(type.GetElementType());
            return;
        }
        if (type.IsGenericParameter)
        {
            foreach (var constraint in type.GetGenericParameterConstraints())
            {
                AddSignatureType(constraint);
            }
            return;
        }
        if (type.IsConstructedGenericType)
        {
            // Walk inheritance once on the definition, not on every expansion
            // of its type arguments. The supplied arguments are visited below.
            AddSignatureType(type.GetGenericTypeDefinition());
        }
        else
        {
            Add(type);
            if (type.BaseType is { } parent)
            {
                AddSignatureType(parent);
            }
            foreach (var contract in type.GetInterfaces())
            {
                AddSignatureType(contract);
            }
        }
        foreach (var argument in type.GetGenericArguments())
        {
            AddSignatureType(argument);
        }
    }

    /// <summary>
    /// Add a reference to an named assembly located in the provided root folder
    /// </summary>
    /// <param name="rootPath"></param>
    /// <param name="assemblyName"></param>
    /// <exception cref="ArgumentException"></exception>
    public void Add(string rootPath, string assemblyName)
    {
        string assemblyPath = Path.Combine(rootPath, assemblyName);

        if (!File.Exists(assemblyPath))
        {
            throw new ArgumentException($"{assemblyPath} not found");
        }
        Add(assemblyPath);
    }

    /// <summary>
    /// Add a reference to the assembly for the given Type
    /// </summary>
    /// <param name="types"></param>
    public void Add(params Type[] types)
    {
        if (types.IsNullOrEmpty())
        {
            return;
        }
        for (int i = 0; i < types.Length; ++i)
        {
            string path = types[i].Assembly.Location;
            if (!Contains(path))
            {
                Add(path);
            }
        }
    }
}


