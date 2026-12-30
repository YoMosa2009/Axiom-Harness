using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Malx_AI.Agent
{
    /// <summary>Text that cannot be read with certainty. The caller refuses the command.</summary>
    internal sealed class UnreadableCommandException(string what) : Exception(what);

    internal abstract record PsNode { public string Src = ""; }
    internal sealed record PsText(string Value, bool Bare = false, bool Number = false) : PsNode;
    /// <summary>Text with variables or $( ) inside; parts are string or PsNode.</summary>
    internal sealed record PsMixed(List<object> Parts, bool Bare = false) : PsNode;
    internal sealed record PsVariable(string Name) : PsNode;
    internal sealed record PsSplat(string Name) : PsNode;
    internal sealed record PsSub(PsBlock Body, bool Array) : PsNode;
    internal sealed record PsParen(PsStatement Body) : PsNode;
    internal sealed record PsHash(List<(PsNode Key, PsStatement Value)> Entries) : PsNode;
    internal sealed record PsScript(PsBlock Body) : PsNode;
    internal sealed record PsType(string Name) : PsNode;
    internal sealed record PsCast(string Type, PsNode Operand) : PsNode;
    internal sealed record PsMember(PsNode Target, PsNode Name, bool Static, List<PsNode>? Arguments) : PsNode;
    internal sealed record PsIndex(PsNode Target, PsNode At) : PsNode;
    internal sealed record PsUnary(string Operator, PsNode Operand) : PsNode;
    internal sealed record PsBinary(string Operator, PsNode Left, PsNode Right) : PsNode;
    internal sealed record PsList(List<PsNode> Items) : PsNode;

    internal abstract record PsStatement { public string Src = ""; }
    internal sealed record PsPipeline(List<PsElement> Elements) : PsStatement;
    internal sealed record PsAssign(PsNode Target, string Operator, PsStatement Value) : PsStatement;
    internal sealed record PsIf(List<(PsStatement Condition, PsBlock Body)> Branches, PsBlock? Else) : PsStatement;
    /// <summary>foreach, for, while and do. The body may run any number of times.</summary>
    internal sealed record PsLoop(string? Variable, PsStatement? Before, PsStatement? Condition, PsStatement? Step, PsBlock Body) : PsStatement;
    internal sealed record PsSwitch(PsStatement Subject, List<(PsNode? Match, PsBlock Body)> Cases) : PsStatement;
    internal sealed record PsTry(PsBlock Body, List<PsBlock> Handlers) : PsStatement;
    internal sealed record PsFunction(string Name, PsBlock Body) : PsStatement;
    internal sealed record PsFlow(PsStatement? Value) : PsStatement;
    internal sealed record PsNested(PsBlock Body) : PsStatement;

    internal sealed record PsBlock(List<PsStatement> Statements, List<string> Parameters);
    internal sealed record PsRedirect(PsNode? Target);
    internal sealed record PsElement(PsNode? Expression, PsCommand? Command, List<PsRedirect> Redirects);
    internal sealed record PsCommand(PsNode Name, char Call, List<PsNode> Arguments, string Src);

    /// <summary>
    /// Reads Windows PowerShell 5.1 text into a small tree, so that CommandSafetyReviewer can follow what a command
    /// would touch. It runs nothing. Anything it does not know is an UnreadableCommandException, never a guess.
    /// </summary>
    internal sealed class PowerShellReader
    {
        private const int MaxLength = 65536, MaxDepth = 60;

        private readonly string _text;
        private int _at, _depth;
        private bool _noComma;

        private PowerShellReader(string text) => _text = text;

        public static PsBlock Read(string command)
        {
            if (command.Length > MaxLength)
                throw new UnreadableCommandException("a command too long to check");
            var clean = new StringBuilder(command.Length);
            for (int i = 0; i < command.Length; i++)
            {
                char c = command[i];
                if (c == '\r')
                {
                    if (i + 1 >= command.Length || command[i + 1] != '\n')
                        clean.Append('\n');
                    continue;
                }
                // PowerShell reads typographic quotes and dashes like the plain ones.
                clean.Append(c switch
                {
                    '\u2018' or '\u2019' or '\u201A' or '\u201B' => '\'',
                    '\u201C' or '\u201D' or '\u201E' => '"',
                    '\u2013' or '\u2014' or '\u2015' => '-',
                    '\n' or '\t' => c,
                    _ when char.IsWhiteSpace(c) => ' ',
                    _ when char.IsControl(c) || c is >= '\uE000' and <= '\uF8FF' || char.GetUnicodeCategory(c) == UnicodeCategory.Format
                        => throw new UnreadableCommandException("a hidden character in the command"),
                    _ => c
                });
            }
            var reader = new PowerShellReader(clean.ToString());
            return reader.ReadBlock('\0');
        }

        // ---- characters

        private char Peek(int ahead = 0) => _at + ahead < _text.Length ? _text[_at + ahead] : '\0';
        private bool End => _at >= _text.Length;
        private bool Has(string what) => string.CompareOrdinal(_text, _at, what, 0, what.Length) == 0;

        private bool Take(string what)
        {
            if (!Has(what))
                return false;
            _at += what.Length;
            return true;
        }

        private Match Next(Regex regex) => regex.Match(_text, _at);

        private static UnreadableCommandException Bad(string what) => new(what);

        private T From<T>(int start, T node) where T : PsNode
        {
            node.Src = _text[start.._at];
            return node;
        }

        private void Enter()
        {
            if (++_depth > MaxDepth)
                throw Bad("a command nested too deeply");
        }

        /// <summary>Skips spaces, comments and continued lines; with newLines also line breaks.</summary>
        private void Skip(bool newLines = false)
        {
            while (!End)
            {
                char c = Peek();
                if (c is ' ' or '\t' || (newLines && c == '\n'))
                    _at++;
                else if (c == '`' && Peek(1) == '\n')
                    _at += 2;
                else if (c == '#')
                    while (!End && Peek() != '\n')
                        _at++;
                else if (c == '<' && Peek(1) == '#')
                {
                    int close = _text.IndexOf("#>", _at + 2, StringComparison.Ordinal);
                    if (close < 0)
                        throw Bad("an unclosed comment");
                    _at = close + 2;
                }
                else
                    break;
            }
        }

        // ---- statements

        private static readonly Regex Keyword = new(@"\G[A-Za-z]+(?![\w\-.\\/:*?])", RegexOptions.Compiled);

        private string PeekKeyword() => Next(Keyword) is { Success: true } match ? match.Value.ToLowerInvariant() : "";

        private PsBlock ReadBlock(char end)
        {
            Enter();
            bool comma = _noComma;
            _noComma = false;
            var statements = new List<PsStatement>();
            var parameters = new List<string>();
            while (true)
            {
                Skip(true);
                if (Peek() == ';')
                {
                    _at++;
                    continue;
                }
                if (End)
                {
                    if (end != '\0')
                        throw Bad("an unclosed bracket");
                    break;
                }
                if (Peek() == end)
                {
                    _at++;
                    break;
                }
                string word = PeekKeyword();
                if (word == "param" && statements.Count == 0)
                {
                    _at += 5;
                    parameters.AddRange(ReadParameters());
                    continue;
                }
                if (word is "begin" or "process" or "end" or "dynamicparam")
                {
                    _at += word.Length;
                    statements.Add(new PsNested(ReadBraces()));
                    continue;
                }
                PsStatement statement = ReadStatement();
                statements.Add(statement);
                Skip();
                if (Take("&&") || Take("||"))
                {
                    Skip(true);
                    if (End || Peek() == end)
                        throw Bad("an operator with nothing after it");
                    continue;
                }
                bool closed = statement is PsIf or PsLoop or PsSwitch or PsTry or PsFunction;
                if (!closed && !End && Peek() is not (';' or '\n') && Peek() != end)
                    throw Bad("syntax that is not PowerShell 5.1");
            }
            _depth--;
            _noComma = comma;
            return new PsBlock(statements, parameters);
        }

        private PsBlock ReadBraces()
        {
            Skip(true);
            if (!Take("{"))
                throw Bad("syntax that is not PowerShell 5.1");
            return ReadBlock('}');
        }

        private List<string> ReadParameters()
        {
            var names = new List<string>();
            Skip(true);
            if (!Take("("))
                throw Bad("syntax that is not PowerShell 5.1");
            while (true)
            {
                Skip(true);
                if (Take(")"))
                    return names;
                if (Take(","))
                    continue;
                if (Peek() == '[')
                {
                    ReadTypeName();
                    continue;
                }
                if (Peek() != '$' || ReadVariable() is not PsVariable variable)
                    throw Bad("a parameter that cannot be read");
                names.Add(variable.Name);
                Skip(true);
                if (Peek() == '=')
                {
                    _at++;
                    Skip(true);
                    bool comma = _noComma;
                    _noComma = true;
                    ReadBinary(0);
                    _noComma = comma;
                }
            }
        }

        private PsStatement ReadStatement()
        {
            Skip(true);
            int start = _at;
            PsStatement statement = ReadStatementCore();
            statement.Src = _text[start.._at];
            return statement;
        }

        private PsStatement InParentheses()
        {
            Skip(true);
            if (!Take("("))
                throw Bad("syntax that is not PowerShell 5.1");
            return CloseParenthesis();
        }

        private PsStatement CloseParenthesis()
        {
            Enter();
            bool comma = _noComma;
            _noComma = false;
            PsStatement inner = ReadStatement();
            Skip(true);
            if (!Take(")"))
                throw Bad("an unclosed bracket");
            _noComma = comma;
            _depth--;
            return inner;
        }

        private PsStatement ReadStatementCore()
        {
            string word = PeekKeyword();
            switch (word)
            {
                case "if":
                    _at += 2;
                    var branches = new List<(PsStatement, PsBlock)> { (InParentheses(), ReadBraces()) };
                    PsBlock? otherwise = null;
                    while (otherwise == null)
                    {
                        int back = _at;
                        Skip(true);
                        string next = PeekKeyword();
                        if (next == "elseif")
                        {
                            _at += 6;
                            branches.Add((InParentheses(), ReadBraces()));
                        }
                        else if (next == "else")
                        {
                            _at += 4;
                            otherwise = ReadBraces();
                        }
                        else
                        {
                            _at = back;
                            break;
                        }
                    }
                    return new PsIf(branches, otherwise);

                case "foreach":
                    _at += 7;
                    Skip(true);
                    if (!Take("("))
                        throw Bad("a foreach that cannot be read");
                    Skip(true);
                    if (Peek() != '$' || ReadVariable() is not PsVariable item)
                        throw Bad("a foreach that cannot be read");
                    Skip(true);
                    if (PeekKeyword() != "in")
                        throw Bad("a foreach that cannot be read");
                    _at += 2;
                    PsStatement source = CloseParenthesis();
                    return new PsLoop(item.Name, source, null, null, ReadBraces());

                case "for":
                    _at += 3;
                    Skip(true);
                    if (!Take("("))
                        throw Bad("a for that cannot be read");
                    var clauses = new PsStatement?[3];
                    for (int i = 0; i < 3; i++)
                    {
                        Skip(true);
                        if (Peek() is not (';' or ')'))
                            clauses[i] = ReadStatement();
                        Skip(true);
                        if (i < 2 && !Take(";"))
                            throw Bad("a for that cannot be read");
                    }
                    if (!Take(")"))
                        throw Bad("a for that cannot be read");
                    return new PsLoop(null, clauses[0], clauses[1], clauses[2], ReadBraces());

                case "while":
                    _at += 5;
                    return new PsLoop(null, null, InParentheses(), null, ReadBraces());

                case "do":
                    _at += 2;
                    PsBlock body = ReadBraces();
                    Skip(true);
                    string until = PeekKeyword();
                    if (until is not ("while" or "until"))
                        throw Bad("a do that cannot be read");
                    _at += 5;
                    return new PsLoop(null, null, InParentheses(), null, body);

                case "switch":
                    _at += 6;
                    Skip(true);
                    while (Next(new Regex(@"\G-(\w+)")) is { Success: true } option)
                    {
                        if (option.Groups[1].Value.ToLowerInvariant() is not ("regex" or "wildcard" or "exact" or "casesensitive"))
                            throw Bad("a switch that reads a file");
                        _at += option.Length;
                        Skip(true);
                    }
                    PsStatement subject = InParentheses();
                    Skip(true);
                    if (!Take("{"))
                        throw Bad("a switch that cannot be read");
                    var cases = new List<(PsNode?, PsBlock)>();
                    while (true)
                    {
                        Skip(true);
                        if (Take(";"))
                            continue;
                        if (Take("}"))
                            return new PsSwitch(subject, cases);
                        PsNode match = Peek() is '$' or '"' or '\'' or '(' or '{' or '@' or '[' ? ReadBinary(0) : ReadBare();
                        cases.Add((match, ReadBraces()));
                    }

                case "try":
                    _at += 3;
                    PsBlock tried = ReadBraces();
                    var handlers = new List<PsBlock>();
                    while (true)
                    {
                        int back = _at;
                        Skip(true);
                        string next = PeekKeyword();
                        if (next is not ("catch" or "finally"))
                        {
                            _at = back;
                            return new PsTry(tried, handlers);
                        }
                        _at += next.Length;
                        Skip(true);
                        while (next == "catch" && Peek() is '[' or ',')
                        {
                            if (!Take(","))
                                ReadTypeName();
                            Skip(true);
                        }
                        handlers.Add(ReadBraces());
                    }

                case "function" or "filter":
                    _at += word.Length;
                    Skip(true);
                    Match name = Next(new Regex(@"\G[\w\-]+"));
                    if (!name.Success)
                        throw Bad("a function whose name cannot be read");
                    _at += name.Length;
                    Skip(true);
                    List<string> parameters = Peek() == '(' ? ReadParameters() : [];
                    PsBlock code = ReadBraces();
                    code.Parameters.AddRange(parameters);
                    return new PsFunction(name.Value, code);

                case "return" or "exit" or "throw" or "break" or "continue":
                    _at += word.Length;
                    Skip();
                    return new PsFlow(End || Peek() is ';' or '\n' or '}' or ')' ? null : ReadStatement());

                case "trap" or "data" or "class" or "enum" or "using" or "workflow" or "configuration" or "parallel" or "sequence" or "inlinescript":
                    throw Bad($"a '{word}' block");
            }
            return ReadPipeline();
        }

        private static readonly Regex Assignment = new(@"\G(?:[+\-*/%]?=)(?!=)", RegexOptions.Compiled);

        private PsStatement ReadPipeline()
        {
            var elements = new List<PsElement>();
            while (true)
            {
                Skip(elements.Count > 0);
                PsElement element = ReadElement();
                if (elements.Count == 0 && element is { Expression: { } target, Redirects.Count: 0 } && Next(Assignment) is { Success: true } assignment)
                {
                    _at += assignment.Length;
                    return new PsAssign(target, assignment.Value, ReadStatement());
                }
                elements.Add(element);
                Skip();
                if (Peek() != '|' || Peek(1) == '|')
                    return new PsPipeline(elements);
                _at++;
            }
        }

        private static readonly Regex NumberText = new(@"\G(?:0x[0-9a-f]+|(?:\d+(?:\.\d+)?|\.\d+)(?:e[+-]?\d+)?)(?:[dl]?(?:[kmgtp]b)?)(?![\w])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex UnaryWord = new(@"\G-(not|bnot|join|split|isplit|csplit)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private bool AtExpression()
        {
            char c = Peek();
            if (c is '$' or '"' or '\'' or '(' or '[' or '{' or '!' or '+' or ',')
                return true;
            if (c == '@')
                return Peek(1) is '(' or '{' or '"' or '\'' ? true : throw Bad("a command that starts with '@'");
            if (c == '-')
                return char.IsAsciiDigit(Peek(1)) || Peek(1) is '$' or '(' or '-' or '.' || Next(UnaryWord).Success ? true : throw Bad("a command that starts with '-'");
            if (char.IsAsciiDigit(c) || (c == '.' && char.IsAsciiDigit(Peek(1))))
            {
                Match number = Next(NumberText);
                int after = _at + number.Length;
                return number.Success && (after >= _text.Length || " \t\n;|)},+*/%-=".Contains(_text[after]) || string.CompareOrdinal(_text, after, "..", 0, 2) == 0);
            }
            return false;
        }

        private PsElement ReadElement()
        {
            var redirects = new List<PsRedirect>();
            int start = _at;
            if (End || Peek() is '|' or ';' or ')' or '}')
                throw Bad("syntax that is not PowerShell 5.1");
            if (Peek() is '>' or '<')
                throw Bad("a redirection with no command");
            char call = Peek() == '&' && Peek(1) != '&' ? '&' : Peek() == '.' && Peek(1) is ' ' or '\t' or '"' or '\'' or '$' or '(' or '{' ? '.' : '\0';
            if (call == '\0' && AtExpression())
            {
                PsNode expression = ReadBinary(0);
                while (true)
                {
                    Skip();
                    if (!ReadRedirect(redirects))
                        return new PsElement(expression, null, redirects);
                }
            }

            if (call != '\0')
            {
                _at++;
                Skip();
            }
            PsNode name = ReadArgument(redirects) ?? throw Bad("a command with no name");
            var arguments = new List<PsNode>();
            while (true)
            {
                Skip();
                if (End || Peek() is ';' or '\n' or '|' or ')' or '}' || Has("&&"))
                    break;
                if (ReadRedirect(redirects))
                    continue;
                if (Peek() is '&' or '<')
                    throw Bad("an operator that Windows PowerShell does not have");
                if (Has("--%"))
                    throw Bad("--%, which hands over text unread");
                arguments.Add(ReadArgument(redirects) ?? throw Bad("an argument that cannot be read"));
            }
            return new PsElement(null, new PsCommand(name, call, arguments, _text[start.._at]), redirects);
        }

        private static readonly Regex RedirectText = new(@"\G[1-6*]?>(?:&[12]|>)?", RegexOptions.Compiled);

        private bool ReadRedirect(List<PsRedirect> redirects)
        {
            Match redirect = Next(RedirectText);
            if (!redirect.Success)
                return false;
            _at += redirect.Length;
            if (redirect.Value.Contains('&'))
                return true;
            Skip();
            redirects.Add(new PsRedirect(ReadArgument(redirects) ?? throw Bad("a redirection with no target")));
            return true;
        }

        // ---- arguments

        private static bool EndsBare(char c) => c is '\0' or ' ' or '\t' or '\n' or ';' or '|' or '&' or '(' or ')' or '{' or '}' or ',';

        /// <summary>One argument, or several joined by commas.</summary>
        private PsNode? ReadArgument(List<PsRedirect> redirects)
        {
            int start = _at;
            bool unary = Peek() == ',';
            if (unary)
            {
                _at++;
                Skip(true);
            }
            PsNode? first = ReadOneArgument();
            if (first == null)
                return null;
            var items = new List<PsNode> { first };
            while (true)
            {
                int back = _at;
                Skip();
                if (Peek() != ',')
                {
                    _at = back;
                    break;
                }
                _at++;
                Skip(true);
                items.Add(ReadOneArgument() ?? throw Bad("a list that cannot be read"));
            }
            return items.Count == 1 && !unary ? first : From(start, new PsList(items));
        }

        private PsNode? ReadOneArgument()
        {
            int start = _at;
            switch (Peek())
            {
                case '"' or '\'' or '(' or '{':
                    return ReadPostfix(start, ReadPrimary());
                case '@':
                    if (Peek(1) is '(' or '{' or '"' or '\'')
                        return ReadPostfix(start, ReadPrimary());
                    Match splat = Next(new Regex(@"\G@(\w+)(?=[\s;|)}]|\z)"));
                    if (!splat.Success)
                        break;
                    _at += splat.Length;
                    return From(start, new PsSplat(splat.Groups[1].Value.ToLowerInvariant()));
                case '$' when Peek(1) is '(':
                    return ReadPostfix(start, ReadPrimary());
                case '$':
                    if (ReadVariable() is { } variable)
                    {
                        // "$x\sub" is one text; "$x.Path\sub" and "$x[0]\sub" are two arguments.
                        if (EndsBare(Peek()) || Peek() == '[' || (Peek() == '.' && (char.IsLetter(Peek(1)) || Peek(1) is '_' or '$' or '"' or '\'' or '(')) || Has("::"))
                            return ReadPostfix(start, From(start, variable));
                    }
                    _at = start;
                    break;
            }
            return EndsBare(Peek()) ? null : ReadBare();
        }

        /// <summary>An unquoted word, with whatever quoted text and variables stand inside it.</summary>
        private PsNode ReadBare()
        {
            int start = _at;
            var parts = new List<object>();
            var buffer = new StringBuilder();
            while (!EndsBare(Peek()))
            {
                char c = Peek();
                if (c == '`')
                {
                    buffer.Append(ReadEscape());
                }
                else if (c == '\'')
                {
                    buffer.Append(ReadSingleQuoted());
                }
                else if (c == '"')
                {
                    _at++;
                    ReadExpandable(parts, buffer, '"');
                }
                else if (c == '$')
                {
                    ReadEmbedded(parts, buffer);
                }
                else
                {
                    buffer.Append(c);
                    _at++;
                }
            }
            return From(start, Compose(parts, buffer, bare: true));
        }

        private static PsNode Compose(List<object> parts, StringBuilder buffer, bool bare)
        {
            if (parts.Count == 0)
                return new PsText(buffer.ToString(), bare, bare && Regex.IsMatch(buffer.ToString(), @"\A-?\d+(\.\d+)?\z"));
            if (buffer.Length > 0)
                parts.Add(buffer.ToString());
            return new PsMixed(parts, bare);
        }

        private string ReadEscape()
        {
            _at++;
            if (End)
                throw Bad("a trailing backtick");
            char c = _text[_at++];
            return c switch
            {
                '\n' => "", '0' => "\0", 'a' => "\a", 'b' => "\b", 'f' => "\f", 'n' => "\n", 'r' => "\r", 't' => "\t", 'v' => "\v",
                _ => c.ToString()
            };
        }

        private string ReadSingleQuoted()
        {
            var text = new StringBuilder();
            _at++;
            while (!End)
            {
                char c = _text[_at++];
                if (c != '\'')
                {
                    text.Append(c);
                }
                else if (Peek() == '\'')
                {
                    text.Append('\'');
                    _at++;
                }
                else
                {
                    return text.ToString();
                }
            }
            throw Bad("an unclosed quote");
        }

        /// <summary>Reads "..." after its opening quote, or with close = '\0' the rest of the text.</summary>
        private void ReadExpandable(List<object> parts, StringBuilder buffer, char close)
        {
            while (!End)
            {
                char c = Peek();
                if (c == '`')
                {
                    buffer.Append(ReadEscape());
                }
                else if (c == '"' && close == '"')
                {
                    _at++;
                    if (Peek() != '"')
                        return;
                    buffer.Append('"');
                    _at++;
                }
                else if (c == '$')
                {
                    ReadEmbedded(parts, buffer);
                }
                else
                {
                    buffer.Append(c);
                    _at++;
                }
            }
            if (close != '\0')
                throw Bad("an unclosed quote");
        }

        private void ReadEmbedded(List<object> parts, StringBuilder buffer)
        {
            int start = _at;
            PsNode? node;
            if (Has("$("))
            {
                _at += 2;
                node = From(start, new PsSub(ReadBlock(')'), false));
            }
            else
            {
                node = ReadVariable();
            }
            if (node == null)
            {
                buffer.Append('$');
                _at = start + 1;
                return;
            }
            if (buffer.Length > 0)
                parts.Add(buffer.ToString());
            buffer.Clear();
            parts.Add(From(start, node));
        }

        private static readonly Regex VariableText = new(@"\G\$(?:(?<braced>\{[^{}`\n]+\})|(?<name>(?:\w+:(?=\w))?[\w?]+)|(?<name>[$^]))", RegexOptions.Compiled);

        private PsNode? ReadVariable()
        {
            if (Has("${") && !Next(VariableText).Success)
                throw Bad("a variable name that cannot be read");
            Match match = Next(VariableText);
            if (!match.Success)
                return null;
            _at += match.Length;
            string name = (match.Groups["braced"].Success ? match.Groups["braced"].Value[1..^1] : match.Groups["name"].Value).ToLowerInvariant();
            int colon = name.IndexOf(':');
            if (colon >= 0)
            {
                string drive = name[..colon];
                if (drive is "global" or "script" or "local" or "private" or "using" or "variable")
                    name = name[(colon + 1)..];
                else if (drive != "env")
                    throw Bad($"${{{name}}}, which reads something other than a variable");
            }
            return new PsVariable(name) { Src = match.Value };
        }

        // ---- expressions

        private static readonly Regex WordOperator = new(
            @"\G-(?:(?<logic>and|or|xor)|(?<bits>band|bor|bxor)|(?<compare>[ci]?(?:eq|ne|gt|ge|lt|le|like|notlike|match|notmatch|replace|split|contains|notcontains|in|notin)|join|is|isnot|as|shl|shr)|(?<format>f))(?![\w-])",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>The binary operator here, when it belongs to this level (0 binds loosest, 7 tightest).</summary>
        private string? TakeOperator(int level)
        {
            char c = Peek();
            if (c == '-' && Next(WordOperator) is { Success: true } word)
            {
                int found = word.Groups["logic"].Success ? 0 : word.Groups["bits"].Success ? 1 : word.Groups["compare"].Success ? 2 : 5;
                if (found != level)
                    return null;
                _at += word.Length;
                return word.Value[1..].ToLowerInvariant();
            }
            if (level == 6 && Take(".."))
                return "..";
            if (level == 7 && c == ',' && !_noComma)
            {
                _at++;
                return ",";
            }
            if (Peek(1) != '=' && ((level == 3 && c is '+' or '-') || (level == 4 && c is '*' or '/' or '%')))
            {
                _at++;
                return c.ToString();
            }
            return null;
        }

        private PsNode ReadBinary(int level)
        {
            if (level == 8)
                return ReadUnary();
            int start = _at;
            PsNode left = ReadBinary(level + 1);
            List<PsNode>? list = null;
            while (true)
            {
                int back = _at;
                Skip();
                string? op = TakeOperator(level);
                if (op == null)
                {
                    _at = back;
                    break;
                }
                Skip(true);
                PsNode right = ReadBinary(level + 1);
                if (op == ",")
                    (list ??= [left]).Add(right);
                else
                    left = From(start, new PsBinary(op, left, right));
            }
            return list == null ? left : From(start, new PsList(list));
        }

        private PsNode ReadUnary()
        {
            Enter();
            int start = _at;
            PsNode node;
            if (Next(UnaryWord) is { Success: true } word)
            {
                _at += word.Length;
                Skip();
                node = From(start, new PsUnary(word.Groups[1].Value.ToLowerInvariant(), ReadUnary()));
            }
            else if (Take("++") || Take("--"))
            {
                Skip();
                node = From(start, new PsUnary("++", ReadUnary()));
            }
            else if (Peek() is '!' or '+' or ',' or '-')
            {
                string op = _text[_at++].ToString();
                Skip();
                node = From(start, new PsUnary(op == "!" ? "not" : op, ReadUnary()));
            }
            else if (Peek() == '[')
            {
                string type = ReadTypeName();
                if (Has("::"))
                {
                    node = ReadPostfix(start, From(start, new PsType(type)));
                }
                else
                {
                    int back = _at;
                    Skip();
                    bool operand = Peek() is '$' or '"' or '\'' or '(' or '@' or '[' or '{' || char.IsAsciiDigit(Peek())
                        || (Peek() == '-' && (char.IsAsciiDigit(Peek(1)) || Peek(1) is '$' or '('));
                    if (operand)
                    {
                        node = From(start, new PsCast(type, ReadUnary()));
                    }
                    else
                    {
                        _at = back;
                        node = ReadPostfix(start, From(start, new PsType(type)));
                    }
                }
            }
            else
            {
                node = ReadPostfix(start, ReadPrimary());
            }
            _depth--;
            return node;
        }

        /// <summary>The text between [ and its ], such as "string[]" or "System.IO.File".</summary>
        private string ReadTypeName()
        {
            int start = ++_at, open = 1;
            for (; !End; _at++)
            {
                char c = Peek();
                if (c is '\'' or '"')
                {
                    // Only an attribute holds quotes, as in [ValidateSet('a')].
                    if (c == '\'')
                        ReadSingleQuoted();
                    else
                    {
                        _at++;
                        ReadExpandable([], new StringBuilder(), '"');
                    }
                    _at--;
                }
                else if (c == '[')
                {
                    open++;
                }
                else if (c == ']' && --open == 0)
                {
                    string name = _text[start.._at].Trim();
                    _at++;
                    return name;
                }
            }
            throw Bad("an unclosed bracket");
        }

        private PsNode ReadPrimary()
        {
            int start = _at;
            char c = Peek();
            if (c == '\'')
                return From(start, new PsText(ReadSingleQuoted()));
            if (c == '"')
            {
                _at++;
                var parts = new List<object>();
                var buffer = new StringBuilder();
                ReadExpandable(parts, buffer, '"');
                return From(start, Compose(parts, buffer, bare: false));
            }
            if (c == '(')
            {
                _at++;
                return From(start, new PsParen(CloseParenthesis()));
            }
            if (c == '{')
            {
                _at++;
                return From(start, new PsScript(ReadBlock('}')));
            }
            if (Take("$("))
                return From(start, new PsSub(ReadBlock(')'), false));
            if (Take("@("))
                return From(start, new PsSub(ReadBlock(')'), true));
            if (Take("@{"))
                return ReadHash(start);
            if (Has("@'") || Has("@\""))
                return ReadHereString(start);
            if (c == '$' && ReadVariable() is { } variable)
                return From(start, variable);
            if (Next(NumberText) is { Success: true } number)
            {
                _at += number.Length;
                return From(start, new PsText(number.Value, false, true));
            }
            throw Bad("syntax that is not PowerShell 5.1");
        }

        private PsNode ReadHereString(int start)
        {
            bool expands = Peek(1) == '"';
            _at += 2;
            while (Peek() is ' ' or '\t')
                _at++;
            if (Peek() != '\n')
                throw Bad("a here-string that cannot be read");
            int close = _text.IndexOf(expands ? "\n\"@" : "\n'@", _at, StringComparison.Ordinal);
            if (close < 0)
                throw Bad("an unclosed here-string");
            string body = close > _at ? _text[(_at + 1)..close] : "";
            _at = close + 3;
            if (!expands)
                return From(start, new PsText(body));
            var inner = new PowerShellReader(body) { _depth = _depth + 1 };
            var parts = new List<object>();
            var buffer = new StringBuilder();
            inner.ReadExpandable(parts, buffer, '\0');
            return From(start, Compose(parts, buffer, bare: false));
        }

        private PsNode ReadHash(int start)
        {
            Enter();
            bool comma = _noComma;
            _noComma = false;
            var entries = new List<(PsNode, PsStatement)>();
            while (true)
            {
                Skip(true);
                if (Take(";"))
                    continue;
                if (Take("}"))
                    break;
                int at = _at;
                PsNode key;
                if (Next(new Regex(@"\G[\w\-.]+(?=\s*=)")) is { Success: true } word)
                {
                    _at += word.Length;
                    key = From(at, new PsText(word.Value));
                }
                else
                {
                    key = ReadUnary();
                }
                Skip(true);
                if (!Take("="))
                    throw Bad("a hashtable that cannot be read");
                entries.Add((key, ReadStatement()));
            }
            _noComma = comma;
            _depth--;
            return From(start, new PsHash(entries));
        }

        private PsNode ReadPostfix(int start, PsNode node)
        {
            while (true)
            {
                if (Peek() == '[')
                {
                    _at++;
                    bool comma = _noComma;
                    _noComma = false;
                    Skip(true);
                    PsNode at = ReadBinary(0);
                    Skip(true);
                    if (!Take("]"))
                        throw Bad("an index that cannot be read");
                    _noComma = comma;
                    node = From(start, new PsIndex(node, at));
                }
                else if (Has("::") || (Peek() == '.' && Peek(1) != '.'))
                {
                    bool isStatic = Has("::");
                    _at += isStatic ? 2 : 1;
                    int at = _at;
                    PsNode name;
                    if (Next(new Regex(@"\G\w+")) is { Success: true } word)
                    {
                        _at += word.Length;
                        name = From(at, new PsText(word.Value));
                    }
                    else if (Peek() is '"' or '\'' or '$' or '(')
                    {
                        name = ReadPrimary();
                    }
                    else
                    {
                        throw Bad("a member name that cannot be read");
                    }
                    List<PsNode>? arguments = null;
                    if (Peek() == '(')
                    {
                        _at++;
                        arguments = [];
                        bool comma = _noComma;
                        _noComma = true;
                        while (true)
                        {
                            Skip(true);
                            if (Take(")"))
                                break;
                            if (Take(","))
                                continue;
                            int before = _at;
                            arguments.Add(ReadBinary(0));
                            if (_at == before)
                                throw Bad("an argument that cannot be read");
                        }
                        _noComma = comma;
                    }
                    else if (Peek() == '{')
                    {
                        arguments = [ReadPrimary()];
                    }
                    node = From(start, new PsMember(node, name, isStatic, arguments));
                }
                else if (Has("++") || Has("--"))
                {
                    _at += 2;
                    node = From(start, new PsUnary("++", node));
                }
                else
                {
                    return node;
                }
            }
        }
    }
}
