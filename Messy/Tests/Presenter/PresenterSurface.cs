using System.Globalization;
using System.Runtime.Loader;
using Mono.Cecil;
using PublicApiGenerator;

namespace Messy.Tests.Presenter;

/// <summary>
/// An assembly's part of the presenter's surface (decision 514): what DocFX's filter lets through of its public and
/// protected types and members, the symbols the API reference has a page or a line for. Read with Cecil, so an assembly
/// needing Godot is read without loading Godot. Its public API is written by PublicApiGenerator from a copy in which
/// whatever the filter leaves out is made internal, and the attributes the file's <c>attributeRules</c> hide are
/// removed from types and members. The attributes the compiler writes (tuple names, <c>scoped</c>, <c>params</c>) keep
/// PublicApiGenerator's rendering, where the reference shows them as C# does.
/// </summary>
internal sealed class PresenterSurface : IDisposable
{
    private readonly ApiFilter _filter;
    private readonly DefaultAssemblyResolver _resolver;
    private readonly AssemblyDefinition _assembly;
    private readonly string _folder;
    private readonly List<ApiSymbol> _symbols = [];
    private readonly List<ApiSymbol> _seen = [];

    private PresenterSurface(ApiFilter filter, string path)
    {
        _filter = filter;
        _folder =
            Path.GetDirectoryName(Path.GetFullPath(path))
            ?? throw new ArgumentException($"{path} is no assembly's file.", nameof(path));
        _resolver = new DefaultAssemblyResolver();
        _resolver.AddSearchDirectory(_folder);
        _resolver.AddSearchDirectory(AppContext.BaseDirectory);
        _resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location));
        _assembly = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { AssemblyResolver = _resolver });
        foreach (var type in _assembly.MainModule.Types)
        {
            if (type.Name != "<Module>")
            {
                Visit(type, Namespace(type.Namespace));
            }
        }
    }

    /// <summary>The assembly's name.</summary>
    public string Name => _assembly.Name.Name;

    /// <summary>Every type and member of the surface, each with its containers up to its namespace.</summary>
    public IReadOnlyList<ApiSymbol> Symbols => _symbols;

    /// <summary>
    /// Every public or protected type the filter was asked about, and the members of those it let through: what a
    /// rule naming one exactly must find.
    /// </summary>
    public IReadOnlyList<ApiSymbol> Seen => _seen;

    /// <summary>Reads the assembly at that path through the filter.</summary>
    public static PresenterSurface Read(ApiFilter filter, string path) => new(filter, path);

    /// <summary>The surface's public API, as PublicApiGenerator writes it.</summary>
    public string PublicApi()
    {
        // PublicApiGenerator reads an assembly's file, resolving what it references beside it and in the tests' own
        // folder: the copy goes in a folder of its own with what the source's folder has that the tests' hasn't
        // (Godot's assemblies, for the game's).
        var folder = Path.Combine(AppContext.BaseDirectory, "PresenterApi", Name);
        Directory.CreateDirectory(folder);
        foreach (var file in Directory.GetFiles(_folder, "*.dll"))
        {
            var name = Path.GetFileName(file);
            if (!File.Exists(Path.Combine(AppContext.BaseDirectory, name)))
            {
                File.Copy(file, Path.Combine(folder, name), overwrite: true);
            }
        }
        var copy = Path.Combine(folder, Name + ".dll");
        _assembly.Write(copy);
        // Loaded for its file's place alone: PublicApiGenerator reads the file with Cecil, and nothing in it runs.
        var context = new AssemblyLoadContext("presenter-api-" + Name, isCollectible: true);
        try
        {
            var options = new ApiGeneratorOptions { IncludeAssemblyAttributes = false };
            return context.LoadFromAssemblyPath(copy).GeneratePublicApi(options);
        }
        finally
        {
            context.Unload();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _assembly.Dispose();
        _resolver.Dispose();
    }

    private void Visit(TypeDefinition type, ApiSymbol? container)
    {
        if (!(type.IsPublic || type.IsNestedPublic || type.IsNestedFamily || type.IsNestedFamilyOrAssembly))
        {
            return;
        }
        var symbol = new ApiSymbol(DocIds.OfType(type), Kind(type), Attributes(type), container);
        _seen.Add(symbol);
        if (!_filter.Includes(symbol))
        {
            if (type.IsNested)
            {
                type.IsNestedAssembly = true;
            }
            else
            {
                type.IsNotPublic = true;
            }
            return;
        }
        _symbols.Add(symbol);
        HideAttributes(type);
        foreach (var method in type.Methods)
        {
            if (method.SemanticsAttributes == MethodSemanticsAttributes.None && Visible(method))
            {
                Member(method, SymbolKinds.Method, symbol, () => method.IsAssembly = true);
            }
        }
        foreach (var field in type.Fields)
        {
            // An enum's value__ is public in IL, but no member C# or DocFX shows.
            if (!field.IsRuntimeSpecialName && (field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly))
            {
                Member(field, SymbolKinds.Field, symbol, () => field.IsAssembly = true);
            }
        }
        foreach (var property in type.Properties)
        {
            MethodDefinition?[] accessors = [property.GetMethod, property.SetMethod];
            if (accessors.AsValueEnumerable().Any(Visible))
            {
                Member(property, SymbolKinds.Property, symbol, () => Hide(accessors));
            }
        }
        foreach (var @event in type.Events)
        {
            MethodDefinition?[] accessors = [@event.AddMethod, @event.RemoveMethod, @event.InvokeMethod];
            if (Visible(@event.AddMethod))
            {
                Member(@event, SymbolKinds.Event, symbol, () => Hide(accessors));
            }
        }
        foreach (var nested in type.NestedTypes)
        {
            Visit(nested, symbol);
        }
    }

    private void Member(IMemberDefinition member, SymbolKinds kind, ApiSymbol type, Action hide)
    {
        var symbol = new ApiSymbol(DocIds.OfMember(member), kind, Attributes(member), type);
        _seen.Add(symbol);
        if (_filter.Includes(symbol))
        {
            _symbols.Add(symbol);
            HideAttributes(member);
        }
        else
        {
            hide();
        }
    }

    private void HideAttributes(ICustomAttributeProvider provider)
    {
        for (var i = provider.CustomAttributes.Count - 1; i >= 0; i--)
        {
            if (!_filter.ShowsAttribute(TypeSymbol(provider.CustomAttributes[i].AttributeType)))
            {
                provider.CustomAttributes.RemoveAt(i);
            }
        }
    }

    private static bool Visible(MethodDefinition? method) =>
        method is not null && (method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly);

    private static void Hide(MethodDefinition?[] accessors)
    {
        foreach (var accessor in accessors)
        {
            accessor?.IsAssembly = true;
        }
    }

    private static SymbolKinds Kind(TypeDefinition type) =>
        type.IsInterface ? SymbolKinds.Interface
        : type.IsEnum ? SymbolKinds.Enum
        : type.IsValueType ? SymbolKinds.Struct
        : type.BaseType?.FullName == "System.MulticastDelegate" ? SymbolKinds.Delegate
        : SymbolKinds.Class;

    /// <summary>An attribute's type as the filter's attribute rules see it, a class in its containers.</summary>
    private static ApiSymbol TypeSymbol(TypeReference type) =>
        new(
            DocIds.OfType(type),
            SymbolKinds.Class,
            [],
            type.DeclaringType is { } outer ? TypeSymbol(outer) : Namespace(type.Namespace)
        );

    /// <summary>A namespace and its parents; null for the global namespace, which DocFX always shows.</summary>
    private static ApiSymbol? Namespace(string name)
    {
        if (name.Length == 0)
        {
            return null;
        }
        var dot = name.LastIndexOf('.');
        return new ApiSymbol(name, SymbolKinds.Namespace, [], dot < 0 ? null : Namespace(name[..dot]));
    }

    private static ApiAttribute[] Attributes(ICustomAttributeProvider provider) =>
        [
            .. provider
                .CustomAttributes.AsValueEnumerable()
                .Select(attribute => new ApiAttribute(
                    DocIds.OfType(attribute.AttributeType),
                    [.. attribute.ConstructorArguments.AsValueEnumerable().Select(Argument)]
                )),
        ];

    /// <summary>
    /// A constructor argument as DocFX writes it to compare it (<c>RoslynFilterData.GetLiteralString</c>): an enum's
    /// value by its field's full name, a type by its uid, an array's items joined by commas, null as <c>null</c>.
    /// </summary>
    private static string Argument(CustomAttributeArgument argument)
    {
        switch (argument.Value)
        {
            case null:
                return "null";
            case CustomAttributeArgument[] items:
                return items.AsValueEnumerable().Select(Argument).JoinToString(",");
            case CustomAttributeArgument boxed:
                return Argument(boxed);
            case TypeReference type:
                return DocIds.OfType(type);
        }
        if (!argument.Type.IsPrimitive && argument.Type.Resolve() is { IsEnum: true } enumType)
        {
            var field = enumType
                .Fields.AsValueEnumerable()
                .FirstOrDefault(field => field.HasConstant && Equals(field.Constant, argument.Value));
            if (field is not null)
            {
                return DocIds.OfType(enumType) + "." + field.Name;
            }
        }
        return Convert.ToString(argument.Value, CultureInfo.InvariantCulture) ?? "";
    }
}
