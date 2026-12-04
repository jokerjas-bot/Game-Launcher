using System.Text;

namespace GameLauncher.Providers.Steam;

/// <summary>Knoten des Valve-Formats (VDF/ACF): entweder ein Wert oder eine Liste von Unterknoten.</summary>
public sealed class VdfNode
{
    private readonly List<KeyValuePair<string, VdfNode>> _children = [];

    public string? Value { get; init; }

    public IReadOnlyList<KeyValuePair<string, VdfNode>> Children => _children;

    /// <summary>Erster Unterknoten dieses Namens (Groß-/Kleinschreibung egal) oder null.</summary>
    public VdfNode? this[string key] =>
        _children.FirstOrDefault(c => c.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;

    public string? GetString(string key) => this[key]?.Value;

    public long GetLong(string key) => long.TryParse(GetString(key), out var number) ? number : 0;

    internal void Add(string key, VdfNode node) => _children.Add(new(key, node));
}

/// <summary>Parser für das Textformat von libraryfolders.vdf und appmanifest_*.acf.</summary>
public static class VdfText
{
    private const int MaxDepth = 64;

    /// <exception cref="FormatException">Wenn der Text unvollständig oder kein VDF ist.</exception>
    public static VdfNode Parse(string text)
    {
        var position = 0;
        var root = new VdfNode();
        ReadChildren(text, ref position, root, 0);
        return root;
    }

    private static void ReadChildren(string text, ref int position, VdfNode parent, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new FormatException("VDF ist zu tief verschachtelt.");
        }

        while (true)
        {
            var key = ReadToken(text, ref position, out var keyIsBrace);
            if (key is null)
            {
                if (depth > 0)
                {
                    throw new FormatException("VDF endet mitten in einem Block.");
                }

                return;
            }

            if (keyIsBrace)
            {
                if (key == "}" && depth > 0)
                {
                    return;
                }

                throw new FormatException($"Unerwartetes '{key}' an Position {position}.");
            }

            var value = ReadToken(text, ref position, out var valueIsBrace)
                        ?? throw new FormatException($"Wert zu '{key}' fehlt.");
            if (!valueIsBrace)
            {
                parent.Add(key, new VdfNode { Value = value });
            }
            else if (value == "{")
            {
                var node = new VdfNode();
                ReadChildren(text, ref position, node, depth + 1);
                parent.Add(key, node);
            }
            else
            {
                throw new FormatException($"Wert zu '{key}' fehlt.");
            }
        }
    }

    private static string? ReadToken(string text, ref int position, out bool isBrace)
    {
        isBrace = false;
        SkipWhitespaceAndComments(text, ref position);
        if (position >= text.Length)
        {
            return null;
        }

        if (text[position] is '{' or '}')
        {
            isBrace = true;
            return text[position++].ToString();
        }

        var token = new StringBuilder();
        if (text[position] != '"')
        {
            while (position < text.Length && !char.IsWhiteSpace(text[position]) && text[position] is not ('{' or '}' or '"'))
            {
                token.Append(text[position++]);
            }

            return token.ToString();
        }

        position++;
        while (position < text.Length && text[position] != '"')
        {
            if (text[position] == '\\' && position + 1 < text.Length)
            {
                position++;
                token.Append(text[position] switch { 'n' => '\n', 't' => '\t', var c => c });
            }
            else
            {
                token.Append(text[position]);
            }

            position++;
        }

        if (position >= text.Length)
        {
            throw new FormatException("VDF endet mitten in einem Text.");
        }

        position++;
        return token.ToString();
    }

    private static void SkipWhitespaceAndComments(string text, ref int position)
    {
        while (position < text.Length)
        {
            if (char.IsWhiteSpace(text[position]) || text[position] == '﻿')
            {
                position++;
            }
            else if (text[position] == '/' && position + 1 < text.Length && text[position + 1] == '/')
            {
                while (position < text.Length && text[position] != '\n')
                {
                    position++;
                }
            }
            else
            {
                return;
            }
        }
    }
}
