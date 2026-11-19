using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Loum.Authoring;

/// <summary>
/// The doc comments of the declarations, for the language server's hover (decision 81): read
/// from the XML documentation file the build writes beside each assembly (decision 133's
/// <c>GenerateDocumentationFile</c>). Without that file, a hover shows only the kind of value.
/// </summary>
internal sealed class DocComments
{
    private readonly Dictionary<string, Dictionary<string, string>?> _byAssembly = new(StringComparer.Ordinal); // looked up only

    /// <summary>The summary of <paramref name="type"/>'s doc comment, as plain text with <c>`code`</c>; empty when there's none.</summary>
    public string Of(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Find(type, $"T:{Name(type)}");
    }

    /// <summary>The summary of the doc comment of <paramref name="type"/>'s field <paramref name="member"/>; empty when there's none.</summary>
    public string Of(Type type, string member)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Find(type, $"F:{Name(type)}.{member}");
    }

    private static string Name(Type type) => (type.FullName ?? type.Name).Replace('+', '.');

    private string Find(Type type, string id)
    {
        // Beside the program, by the assembly's name: a published program's assemblies may have no
        // file of their own (Location empty), and their docs are copied next to it as the build's are.
        var assembly = type.Assembly.GetName().Name ?? "";
        if (!_byAssembly.TryGetValue(assembly, out var members))
            _byAssembly.Add(assembly, members = Read(Path.Combine(AppContext.BaseDirectory, assembly + ".xml")));
        return members?.GetValueOrDefault(id) ?? "";
    }

    private static Dictionary<string, string>? Read(string file)
    {
        if (!File.Exists(file))
            return null;
        try
        {
            var members = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var member in XDocument.Load(file).Descendants("member"))
            {
                if (member.Attribute("name")?.Value is { } name && member.Element("summary") is { } summary)
                    members[name] = Text(summary);
            }
            return members;
        }
        catch (Exception e) when (e is XmlException or IOException or UnauthorizedAccessException)
        {
            return null; // a broken or unreadable file: hover shows the kinds only
        }
    }

    // `<c>x</c>` as `x`, a `<see cref="T:A.B"/>` as `B`, whitespace folded as the comment wraps.
    private static string Text(XElement element)
    {
        var text = new StringBuilder();
        foreach (var node in element.Nodes())
        {
            switch (node)
            {
                case XText plain:
                    text.Append(plain.Value);
                    break;
                case XElement { Name.LocalName: "c" } code:
                    text.Append('`').Append(code.Value).Append('`');
                    break;
                case XElement { Name.LocalName: "see" or "seealso" } see:
                    var cref = see.Attribute("cref")?.Value ?? see.Attribute("langword")?.Value ?? "";
                    text.Append('`').Append(cref[(cref.LastIndexOf('.', StringComparison.Ordinal) + 1)..]).Append('`');
                    break;
                case XElement { Name.LocalName: "paramref" or "typeparamref" } reference:
                    text.Append('`').Append(reference.Attribute("name")?.Value).Append('`');
                    break;
                case XElement other:
                    text.Append(Text(other));
                    break;
            }
        }
        return string.Join(
            ' ',
            text.ToString().Split((char[])[' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)
        );
    }
}
