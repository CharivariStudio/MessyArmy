using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;

namespace Loum.Generators;

/// <summary>
/// A symbol's doc comment as plain text for a console's help (#225, #226): its summary and each parameter's, one line
/// each, a reference by its name. Shared with Loum.Presentation.Generators, which links this file.
/// </summary>
internal static class DocComments
{
    /// <summary>The symbol's summary and each parameter's by name; empty where there's none.</summary>
    public static (string Summary, Dictionary<string, string> Parameters) Of(ISymbol symbol)
    {
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        var xml = symbol.GetDocumentationCommentXml(expandIncludes: false);
        if (string.IsNullOrWhiteSpace(xml))
            return ("", parameters);
        XElement root;
        try
        {
            root = XElement.Parse(xml, LoadOptions.PreserveWhitespace); // a space between two tags is text
        }
        catch (XmlException)
        {
            return ("", parameters); // a broken comment has its own warning; the help is just empty
        }

        foreach (var parameter in root.Elements("param"))
        {
            if (parameter.Attribute("name")?.Value is { } name)
                parameters[name] = Text(parameter);
        }

        return (root.Element("summary") is { } summary ? Text(summary) : "", parameters);
    }

    // An element's text, its references by name, its spaces folded.
    private static string Text(XElement element)
    {
        var text = new StringBuilder();
        Append(element, text);
        return Regex.Replace(text.ToString(), "\\s+", " ", RegexOptions.None, TimeSpan.FromSeconds(1)).Trim();
    }

    private static void Append(XElement element, StringBuilder text)
    {
        foreach (var node in element.Nodes())
        {
            switch (node)
            {
                case XText plain:
                    text.Append(plain.Value);
                    break;
                case XElement { Name.LocalName: "see" or "seealso" } reference when !reference.Nodes().Any():
                    text.Append(Referenced(reference));
                    break;
                case XElement { Name.LocalName: "paramref" or "typeparamref" } reference:
                    text.Append(reference.Attribute("name")?.Value);
                    break;
                case XElement inner:
                    Append(inner, text);
                    break;
            }
        }
    }

    // What a <see/> names: a keyword, or its member's last name (T:Game.Door is Door, M:Game.Door.Open(System.Int32) Open).
    private static string Referenced(XElement reference)
    {
        if (reference.Attribute("langword")?.Value is { } keyword)
            return keyword;
        var cref = reference.Attribute("cref")?.Value ?? "";
        var colon = cref.IndexOf(':');
        if (colon >= 0)
            cref = cref.Substring(colon + 1);
        var call = cref.IndexOf('(');
        if (call >= 0)
            cref = cref.Substring(0, call);
        var name = cref.Substring(cref.LastIndexOf('.') + 1);
        var arity = name.IndexOf('`');
        return arity >= 0 ? name.Substring(0, arity) : name;
    }
}
