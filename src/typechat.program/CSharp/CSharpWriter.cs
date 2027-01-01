// Copyright (c) Microsoft. All rights reserved.

using System.Globalization;
using Microsoft.CodeAnalysis.CSharp;

namespace Microsoft.TypeChat.CSharp;

/// <summary>
/// Experimental
/// Used by the CSharpWriter
/// </summary>
internal class CSharpLang : CodeLanguage
{
    public static class Keywords
    {
        public const string Using = "using";
        public const string Namespace = "namespace";
        public const string Class = "class";
        public const string Return = "return";
        public const string New = "new";
        public const string Async = "async";
        public const string Await = "await";
    }

    public static string TypeOf(string type)
    {
        return $"typeof({type})";
    }

    public static string TypeName(Type type)
    {
        if (type.IsArray)
        {
            // C# writes the outermost rank first: int[,][] is a matrix of vectors.
            var ranks = new StringBuilder();
            do
            {
                ranks.Append('[').Append(',', type.GetArrayRank() - 1).Append(']');
                type = type.GetElementType();
            } while (type.IsArray);
            return TypeName(type) + ranks;
        }
        if (type.ContainsGenericParameters || type.IsByRef || type.IsPointer)
        {
            throw new NotSupportedException($"Cannot emit a C# type reference for {type}.");
        }

        // Reflection puts the enclosing types' arguments first on a constructed nested type.
        Type[] arguments = type.GetGenericArguments();
        var names = new Stack<string>();
        for (var part = type; part is not null; part = part.DeclaringType)
        {
            string name = Identifier(part.Name.Split('`')[0]);
            int inherited = part.DeclaringType?.GetGenericArguments().Length ?? 0;
            int count = part.GetGenericArguments().Length - inherited;
            if (count > 0)
            {
                name += "<" + string.Join(", ", arguments.Skip(inherited).Take(count).Select(TypeName)) + ">";
            }
            names.Push(name);
        }
        if (!string.IsNullOrEmpty(type.Namespace))
        {
            names.Push(string.Join(".", type.Namespace.Split('.').Select(Identifier)));
        }
        return "global::" + string.Join(".", names);
    }

    private static string Identifier(string name)
    {
        if (SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None)
        {
            return "@" + name;
        }
        if (!SyntaxFacts.IsValidIdentifier(name))
        {
            throw new NotSupportedException($"Cannot emit '{name}' as a C# identifier.");
        }
        return name;
    }

    public static string String(string value)
    {
        return SymbolDisplay.FormatLiteral(value, quote: true);
    }

    public static string Double(double value)
    {
        return value.ToString("R", CultureInfo.InvariantCulture) + "D";
    }

    public static class Operators
    {
        public const string Assign = "=";
    }

    public static class Types
    {
        public const string Void = "void";
        public const string Dynamic = "dynamic";
        public const string Var = "var";
        public const string True = "true";
        public const string False = "false";
    }

    public static class Modifiers
    {
        public const string Public = "public";
    }
}

/// <summary>
/// Experimental
/// CSharpWriter can emit enough C# to transpile the current Program grammar
/// </summary>
internal class CSharpWriter : CodeWriter
{
    public CSharpWriter(TextWriter writer)
        : base(writer)
    {
    }

    public CSharpWriter Using(string name)
    {
        SOL().Append(CSharpLang.Keywords.Using).Space().Append(name).Semicolon().EOL();
        return this;
    }

    public CSharpWriter Using(IEnumerable<string> names)
    {
        ArgumentVerify.ThrowIfNull(names, nameof(names));
        foreach (string name in names)
        {
            Using(name);
        }
        return this;
    }

    public CSharpWriter Namespace(string name)
    {
        SOL().Append(CSharpLang.Keywords.Namespace).Space().Append(name).Semicolon().EOL();
        return this;
    }

    public CSharpWriter BeginClass(string name, string? baseName = null)
    {
        EOL().SOL();
        Public().Append(CSharpLang.Keywords.Class).Space().Append(name);
        if (!string.IsNullOrEmpty(baseName))
        {
            Space().Colon().Space().Append(baseName);
        }
        EOL().SOL().LBrace().EOL();
        PushIndent();
        return this;
    }

    public CSharpWriter EndClass()
    {
        PopIndent();
        SOL().RBrace().EOL();
        return this;
    }

    public CSharpWriter BeginDeclareMethod(string name, string? retType)
    {
        SOL();
        if (string.IsNullOrEmpty(retType))
        {
            retType = CSharpLang.Types.Void;
        }
        Public().Append(retType).Space().Append(name).LParan();
        return this;
    }

    public CSharpWriter EndDeclareMethod()
    {
        RParan().EOL();
        return this;
    }

    public CSharpWriter DeclareMethod(string name, string? retType)
    {
        return BeginDeclareMethod(name, retType).EndDeclareMethod();
    }

    public CSharpWriter BeginMethodBody()
    {
        SOL().LBrace().EOL();
        PushIndent();
        return this;
    }

    public CSharpWriter EndMethodBody()
    {
        PopIndent();
        SOL().RBrace().EOL();
        return this;
    }

    public CSharpWriter Variable(string name, Type type, int number = 0)
    {
        return Variable(name, CSharpLang.TypeName(type), false, number);
    }

    public CSharpWriter Variable(string name, string type, bool isArray, int number = 0)
    {
        if (number > 0)
        {
            ArgSep();
        }
        Append(type);
        if (isArray)
        {
            LSquare().RSquare();
        }
        Space().Append(name);
        return this;
    }

    public CSharpWriter Local(string name, string type, bool isArray, bool assign = false)
    {
        Variable(name, type, isArray, 0);
        if (assign)
        {
            Space().Append(CSharpLang.Operators.Assign).Space();
        }
        else
        {
            Semicolon().EOL();
        }
        return this;
    }

    public CSharpWriter Return(string? varName = null)
    {
        SOL().Append(CSharpLang.Keywords.Return);
        if (!string.IsNullOrEmpty(varName))
        {
            Space().Append(varName);
        }
        Semicolon().EOL();
        return this;
    }

    public CSharpWriter BeginMethodCall(string objName, string methodName)
    {
        Append(objName).Period().Append(methodName).LParan();
        return this;
    }

    public CSharpWriter Args(params string[] values)
    {
        if (values is not null)
        {
            for (int i = 0; i < values.Length; ++i)
            {
                if (i > 0)
                {
                    ArgSep();
                }
                Append(values[i]);
            }
        }
        return this;
    }

    public CSharpWriter EndMethodCall(bool inline = false)
    {
        RParan();
        if (!inline)
        {
            Semicolon().EOL();
        }
        return this;
    }

    public CSharpWriter MethodCall(string objName, string methodName, params string[] args)
    {
        BeginMethodCall(objName, methodName);
        {
            Args(args);
        }
        EndMethodCall();
        return this;
    }

    public CSharpWriter StaticCall(string methodName, params string[] args)
    {
        Append(methodName).LParan();
        {
            Args(args);
        }
        RParan();

        return this;
    }

    public CSharpWriter Cast(string type)
    {
        LParan().Append(type).RParan();
        return this;
    }

    public CSharpWriter New(string type)
    {
        Append(CSharpLang.Keywords.New).Space();
        StaticCall(type);
        return this;
    }

    public CSharpWriter Array()
    {
        LSquare().RSquare();
        return this;
    }

    public CSharpWriter BeginArray(string type, int length = 0)
    {
        Append(CSharpLang.Keywords.New).Space();
        Append(type);
        if (length > 0)
        {
            LSquare().Append(length).RBrace();
        }
        else
        {
            Array().LBrace();
        }
        return this;
    }

    public CSharpWriter EndArray()
    {
        RBrace();
        return this;
    }

    public CSharpWriter ArgSep()
    {
        Append(", ");
        return this;
    }

    public CSharpWriter True() { Append(CSharpLang.Types.True); return this; }
    public CSharpWriter False() { Append(CSharpLang.Types.False); return this; }
    public CSharpWriter Literal(string value)
    {
        Append(CSharpLang.String(value));
        return this;
    }
    public CSharpWriter Literal(double value)
    {
        Append(value);
        return this;
    }

    private CSharpWriter Public() { Append(CSharpLang.Modifiers.Public).Space(); return this; }
}
