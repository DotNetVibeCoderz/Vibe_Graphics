namespace Blitz.Net.Samples.Shared;

public enum TokenKind : byte { Plain, Keyword, Type, String, Number, Comment, Punctuation, Method }

/// <summary>A small, allocation-light C# tokenizer for the galleries' code panels (desktop and web share it).</summary>
public static class CodeHighlighter
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract","as","base","bool","break","byte","case","catch","char","class","const","continue","default","do","double","else","enum",
        "event","false","finally","float","for","foreach","get","if","in","init","int","interface","internal","is","long","namespace","new",
        "null","out","override","params","private","protected","public","readonly","record","ref","return","sealed","set","static","string",
        "struct","switch","this","throw","true","try","typeof","uint","ulong","ushort","using","var","virtual","void","when","where","while",
        "with","yield","async","await","nameof","required","goto","lock","value","partial","unsafe","fixed",
    };

    public static List<(TokenKind Kind, string Text)> Tokenize(string code)
    {
        var tokens = new List<(TokenKind, string)>();
        int i = 0, n = code.Length;
        while (i < n)
        {
            char c = code[i];
            int start = i;
            if (c == '/' && i + 1 < n && code[i + 1] == '/')
            {
                while (i < n && code[i] != '\n') i++;
                tokens.Add((TokenKind.Comment, code[start..i]));
            }
            else if (c == '/' && i + 1 < n && code[i + 1] == '*')
            {
                int end = code.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? n : end + 2;
                tokens.Add((TokenKind.Comment, code[start..i]));
            }
            else if (c == '"' || (c == '$' || c == '@') && i + 1 < n && code[i + 1] == '"')
            {
                i += c == '"' ? 1 : 2;
                while (i < n && code[i] != '"') { if (code[i] == '\\') i++; i++; }
                i = Math.Min(n, i + 1);
                tokens.Add((TokenKind.String, code[start..i]));
            }
            else if (c == '\'')
            {
                i++;
                while (i < n && code[i] != '\'') { if (code[i] == '\\') i++; i++; }
                i = Math.Min(n, i + 1);
                tokens.Add((TokenKind.String, code[start..i]));
            }
            else if (char.IsDigit(c))
            {
                while (i < n && (char.IsLetterOrDigit(code[i]) || code[i] == '.' || code[i] == '_')) i++;
                tokens.Add((TokenKind.Number, code[start..i]));
            }
            else if (char.IsLetter(c) || c == '_')
            {
                while (i < n && (char.IsLetterOrDigit(code[i]) || code[i] == '_')) i++;
                string word = code[start..i];
                var kind = Keywords.Contains(word) ? TokenKind.Keyword
                    : char.IsUpper(word[0]) ? (i < n && code[i] == '(' ? TokenKind.Method : TokenKind.Type)
                    : i < n && code[i] == '(' ? TokenKind.Method : TokenKind.Plain;
                tokens.Add((kind, word));
            }
            else if (char.IsWhiteSpace(c))
            {
                while (i < n && char.IsWhiteSpace(code[i])) i++;
                tokens.Add((TokenKind.Plain, code[start..i]));
            }
            else
            {
                i++;
                tokens.Add((TokenKind.Punctuation, code[start..i]));
            }
        }
        return tokens;
    }
}
