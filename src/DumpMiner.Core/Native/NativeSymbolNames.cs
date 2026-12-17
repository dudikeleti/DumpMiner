// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;

namespace DumpMiner.Native;

/// <summary>
/// Makes the names that C++ compilers encode in symbols readable, as native debuggers show a frame's function: its
/// qualified name, without its parameter types, as <c>WKS::gc_heap::mark_object_simple</c>. Template arguments are
/// shown as <c>&lt;…&gt;</c>. A name this reader does not fully understand is kept as the symbol records it.
/// </summary>
internal static class NativeSymbolNames
{
    private const int MaxLength = 4096;

    /// <summary>The readable form of <paramref name="symbol"/>: an Itanium (GCC, Clang) or Microsoft C++ name decoded, any other name as it is.</summary>
    public static string Readable(string symbol)
    {
        if (symbol.Length is < 3 or > MaxLength)
        {
            return symbol;
        }

        try
        {
            return symbol.StartsWith("_Z", StringComparison.Ordinal) ? new Itanium(symbol).Decode() ?? symbol
                : symbol[0] == '?' ? Microsoft.Decode(symbol) ?? symbol
                : symbol;
        }
        catch (FormatException)
        {
            return symbol;
        }
    }

    // The Itanium C++ ABI's mangling, which GCC and Clang use on Linux and macOS. Only what names a function is read:
    // the parameter types that follow it are not. Every name and type that the ABI lets a later part refer back to is
    // recorded, so that a reference inside the name resolves to the right one.
    private sealed class Itanium(string symbol)
    {
        private const string Elided = "<…>";
        private readonly List<string> _substitutions = [];
        private int _at = 2;

        public string? Decode()
        {
            // A compiler's suffix on a copy of a function it optimized, as .cold or .isra.0.
            int dot = symbol.IndexOf('.', StringComparison.Ordinal);
            string clone = dot < 0 ? string.Empty : $" [clone {symbol[dot..]}]";
            string mangled = dot < 0 ? symbol : symbol[..dot];
            symbol = mangled;
            string name = Encoding();
            return name + clone;
        }

        private string Encoding()
        {
            if (Peek() == 'T' && Peek(1) is 'h' or 'v' or 'c')
            {
                char kind = Peek(1);
                _at += 2;
                if (kind == 'c')
                {
                    // A covariant thunk adjusts this and the returned pointer: two offsets, each with its kind.
                    CallOffset(Next());
                    CallOffset(Next());
                }
                else
                {
                    CallOffset(kind);
                }

                return $"{(kind == 'h' ? "non-virtual thunk to " : kind == 'v' ? "virtual thunk to " : "covariant return thunk to ")}{Encoding()}";
            }

            if (Peek() is 'T' or 'G')
            {
                throw new FormatException(); // Virtual tables, type information and guard variables are no functions.
            }

            return Name();
        }

        private void CallOffset(char kind)
        {
            if (kind is not ('h' or 'v'))
            {
                throw new FormatException();
            }

            if (kind == 'v')
            {
                Number();
                Expect('_');
            }

            Number();
            Expect('_');
        }

        private string Name()
        {
            switch (Peek())
            {
                case 'N':
                    return NestedName();
                case 'Z':
                    return LocalName();
            }

            string name;
            if (Peek() == 'S' && Peek(1) == 't')
            {
                _at += 2;
                name = $"std::{UnqualifiedName(null)}";
            }
            else if (Peek() == 'S')
            {
                // A reference to an earlier template's name, which template arguments must follow.
                name = Substitution();
                return Peek() == 'I' ? name + TemplateArguments(name) : throw new FormatException();
            }
            else
            {
                name = UnqualifiedName(null);
            }

            if (Peek() == 'I')
            {
                _substitutions.Add(name);
                name += TemplateArguments(name);
            }

            return name;
        }

        private string NestedName()
        {
            Expect('N');
            while (Peek() is 'r' or 'V' or 'K')
            {
                _at++;
            }

            if (Peek() is 'R' or 'O')
            {
                _at++;
            }

            string? prefix = null;
            string? last = null;
            while (Peek() != 'E')
            {
                string part;
                if (Peek() == 'S' && Peek(1) == 't')
                {
                    _at += 2;
                    part = "std";
                    prefix = prefix is null ? part : throw new FormatException();
                    continue;
                }

                if (Peek() == 'S')
                {
                    prefix = prefix is null ? Substitution() : throw new FormatException();
                    last = LastPart(prefix);
                    continue;
                }

                if (Peek() == 'I')
                {
                    if (prefix is null)
                    {
                        throw new FormatException();
                    }

                    prefix += TemplateArguments(prefix);
                    // The whole name is no scope: a type that it names records it once it ends.
                    if (Peek() != 'E')
                    {
                        _substitutions.Add(prefix);
                    }

                    continue;
                }

                if (Peek() is 'T' || (Peek() == 'D' && Peek(1) is 't' or 'T'))
                {
                    throw new FormatException(); // A template parameter or decltype as a scope.
                }

                if (Peek() == 'M')
                {
                    _at++; // A closure's scope, as a lambda in a variable's initializer: it is not shown.
                    continue;
                }

                part = UnqualifiedName(last);
                last = part;
                prefix = prefix is null ? part : $"{prefix}::{part}";
                if (Peek() != 'E')
                {
                    _substitutions.Add(prefix);
                }
            }

            _at++;
            return prefix ?? throw new FormatException();
        }

        private string LocalName()
        {
            Expect('Z');
            string function = Encoding();
            SkipFunctionType(); // The function's own parameters, which other names do not refer to.
            Expect('E');
            if (Peek() == 's')
            {
                _at++;
                Discriminator();
                return $"{function}::string literal";
            }

            if (Peek() == 'd')
            {
                throw new FormatException(); // A default argument's scope.
            }

            string entity = Name();
            Discriminator();
            return $"{function}::{entity}";
        }

        // The parameter types of a local name's function, up to the E that ends its encoding.
        private void SkipFunctionType()
        {
            while (Peek() != 'E')
            {
                SkipType();
            }
        }

        private void Discriminator()
        {
            if (Peek() == '_')
            {
                _at++;
                if (Peek() == '_')
                {
                    _at++;
                    Number();
                    Expect('_');
                }
                else
                {
                    Number();
                }
            }
        }

        private string UnqualifiedName(string? scope)
        {
            if (Peek() == 'L')
            {
                _at++; // Internal linkage.
            }

            string name;
            char c = Peek();
            if (char.IsAsciiDigit(c))
            {
                name = SourceName();
            }
            else if (c == 'C' && Peek(1) is '1' or '2' or '3' or '4' or '5')
            {
                _at += 2;
                name = Plain(scope ?? throw new FormatException());
            }
            else if (c == 'D' && Peek(1) is '0' or '1' or '2' or '4' or '5')
            {
                _at += 2;
                name = $"~{Plain(scope ?? throw new FormatException())}";
            }
            else if (c == 'U' && Peek(1) == 't')
            {
                _at += 2;
                name = $"{{unnamed type#{SequenceNumber()}}}";
            }
            else if (c == 'U' && Peek(1) == 'l')
            {
                _at += 2;
                while (Peek() != 'E')
                {
                    SkipType();
                }

                _at++;
                name = $"{{lambda#{SequenceNumber()}}}";
            }
            else if (char.IsAsciiLetterLower(c))
            {
                name = OperatorName();
            }
            else
            {
                throw new FormatException();
            }

            while (Peek() == 'B')
            {
                _at++;
                name += $"[abi:{SourceName()}]";
            }

            return name;
        }

        // The number in Ut [n] _ and Ul ... E [n] _: absent for the first, n - 1 + 2 after it.
        private int SequenceNumber()
        {
            int number = char.IsAsciiDigit(Peek()) ? (int)Number() + 2 : 1;
            Expect('_');
            return number;
        }

        private string OperatorName()
        {
            _ = Peek(1);
            string code = symbol.Substring(_at, 2);
            _at += 2;
            string? name = code switch
            {
                "nw" => "new",
                "na" => "new[]",
                "dl" => "delete",
                "da" => "delete[]",
                "ps" => "+",
                "ng" => "-",
                "ad" => "&",
                "de" => "*",
                "co" => "~",
                "pl" => "+",
                "mi" => "-",
                "ml" => "*",
                "dv" => "/",
                "rm" => "%",
                "an" => "&",
                "or" => "|",
                "eo" => "^",
                "aS" => "=",
                "pL" => "+=",
                "mI" => "-=",
                "mL" => "*=",
                "dV" => "/=",
                "rM" => "%=",
                "aN" => "&=",
                "oR" => "|=",
                "eO" => "^=",
                "ls" => "<<",
                "rs" => ">>",
                "lS" => "<<=",
                "rS" => ">>=",
                "eq" => "==",
                "ne" => "!=",
                "lt" => "<",
                "gt" => ">",
                "le" => "<=",
                "ge" => ">=",
                "ss" => "<=>",
                "nt" => "!",
                "aa" => "&&",
                "oo" => "||",
                "pp" => "++",
                "mm" => "--",
                "cm" => ",",
                "pm" => "->*",
                "pt" => "->",
                "cl" => "()",
                "ix" => "[]",
                "qu" => "?",
                "aw" => " co_await",
                _ => null,
            };
            if (name is not null)
            {
                return $"operator{(char.IsAsciiLetter(name[0]) ? " " : string.Empty)}{name}";
            }

            if (code == "cv")
            {
                SkipType();
                return "operator …";
            }

            if (code == "li")
            {
                return $"operator\"\" {SourceName()}";
            }

            throw new FormatException();
        }

        private string SourceName()
        {
            int length = (int)Number();
            if (length <= 0 || _at + length > symbol.Length)
            {
                throw new FormatException();
            }

            string name = symbol.Substring(_at, length);
            _at += length;
            return name.StartsWith("_GLOBAL__N", StringComparison.Ordinal) ? "(anonymous namespace)" : name;
        }

        private string Substitution()
        {
            Expect('S');
            char c = Next();
            string? special = c switch
            {
                't' => "std",
                'a' => "std::allocator",
                'b' => "std::basic_string",
                's' => $"std::basic_string{Elided}",
                'i' => $"std::basic_istream{Elided}",
                'o' => $"std::basic_ostream{Elided}",
                'd' => $"std::basic_iostream{Elided}",
                _ => null,
            };
            if (special is not null)
            {
                return special;
            }

            int index = 0;
            if (c != '_')
            {
                _at--;
                int id = 0;
                while (Peek() != '_')
                {
                    char digit = Next();
                    id = checked((id * 36) + (char.IsAsciiDigit(digit) ? digit - '0' : char.IsAsciiLetterUpper(digit) ? digit - 'A' + 10 : throw new FormatException()));
                }

                _at++;
                index = id + 1;
            }

            return index < _substitutions.Count ? _substitutions[index] : throw new FormatException();
        }

        // Skips template arguments, recording the names and types in them that later parts can refer to.
        private string TemplateArguments(string _)
        {
            Expect('I');
            while (Peek() != 'E')
            {
                SkipTemplateArgument();
            }

            _at++;
            return Elided;
        }

        private void SkipTemplateArgument()
        {
            switch (Peek())
            {
                case 'L':
                    SkipLiteral();
                    break;
                case 'J':
                    _at++;
                    while (Peek() != 'E')
                    {
                        SkipTemplateArgument();
                    }

                    _at++;
                    break;
                case 'X':
                    throw new FormatException(); // An expression.
                default:
                    SkipType();
                    break;
            }
        }

        private void SkipLiteral()
        {
            Expect('L');
            if (Peek() == '_' && Peek(1) == 'Z')
            {
                throw new FormatException(); // An external name as an argument.
            }

            SkipType();
            while (Peek() != 'E')
            {
                _at++;
            }

            _at++;
        }

        private void SkipType()
        {
            char c = Peek();
            switch (c)
            {
                case 'v' or 'w' or 'b' or 'c' or 'a' or 'h' or 's' or 't' or 'i' or 'j' or 'l' or 'm' or 'x' or 'y' or 'n' or 'o'
                    or 'f' or 'd' or 'e' or 'g' or 'z':
                    _at++;
                    return;
                case 'u':
                    _at++;
                    _substitutions.Add("…");
                    _ = SourceName();
                    return;
                case 'r' or 'V' or 'K' or 'P' or 'R' or 'O' or 'C' or 'G':
                    _at++;
                    SkipType();
                    _substitutions.Add("…");
                    return;
                case 'F':
                    _at++;
                    if (Peek() == 'Y')
                    {
                        _at++;
                    }

                    while (Peek() != 'E')
                    {
                        if (Peek() is 'R' or 'O' && Peek(1) == 'E')
                        {
                            _at++;
                            continue;
                        }

                        SkipType();
                    }

                    _at++;
                    _substitutions.Add("…");
                    return;
                case 'A':
                    _at++;
                    if (char.IsAsciiDigit(Peek()))
                    {
                        Number();
                    }

                    Expect('_');
                    SkipType();
                    _substitutions.Add("…");
                    return;
                case 'M':
                    _at++;
                    SkipType();
                    SkipType();
                    _substitutions.Add("…");
                    return;
                case 'T':
                    _at++;
                    if (Peek() != '_')
                    {
                        Number();
                    }

                    Expect('_');
                    _substitutions.Add("…");
                    if (Peek() == 'I')
                    {
                        _ = TemplateArguments("…");
                        _substitutions.Add("…");
                    }

                    return;
                case 'D':
                    SkipBuiltinD();
                    return;
                case 'S' when Peek(1) != 't':
                    _ = Substitution();
                    if (Peek() == 'I')
                    {
                        _ = TemplateArguments("…");
                        _substitutions.Add("…");
                    }

                    return;
                default:
                    // A named class or enumeration.
                    _ = Name();
                    _substitutions.Add("…");
                    return;
            }
        }

        private void SkipBuiltinD()
        {
            char c = Peek(1);
            if (c is 'd' or 'e' or 'f' or 'h' or 'i' or 's' or 'u' or 'a' or 'c' or 'n')
            {
                _at += 2;
                return;
            }

            if (c == 'F')
            {
                _at += 2;
                Number();
                Expect('_');
                return;
            }

            if (c == 'p')
            {
                _at += 2;
                SkipType();
                _substitutions.Add("…");
                return;
            }

            throw new FormatException(); // decltype and the rest.
        }

        private static string LastPart(string name)
        {
            string plain = Plain(name);
            int at = plain.LastIndexOf("::", StringComparison.Ordinal);
            return at < 0 ? plain : plain[(at + 2)..];
        }

        // A class's name for its constructor and destructor: without its template arguments, ABI tags and scope.
        private static string Plain(string name)
        {
            string plain = name.EndsWith(Elided, StringComparison.Ordinal) ? name[..^Elided.Length] : name;
            int tag = plain.IndexOf("[abi:", StringComparison.Ordinal);
            plain = tag > 0 && !plain[tag..].Contains("::", StringComparison.Ordinal) ? plain[..tag] : plain;
            int at = plain.LastIndexOf("::", StringComparison.Ordinal);
            return at < 0 ? plain : plain[(at + 2)..];
        }

        private long Number()
        {
            if (Peek() == 'n')
            {
                _at++;
            }

            int start = _at;
            while (char.IsAsciiDigit(Peek()))
            {
                _at++;
            }

            return _at == start || _at - start > 9 ? throw new FormatException() : long.Parse(symbol.AsSpan(start, _at - start), System.Globalization.CultureInfo.InvariantCulture);
        }

        private void Expect(char c)
        {
            if (Next() != c)
            {
                throw new FormatException();
            }
        }

        private char Next()
        {
            char c = Peek();
            _at++;
            return c;
        }

        private char Peek(int ahead = 0) => _at + ahead < symbol.Length ? symbol[_at + ahead] : throw new FormatException();
    }

    // Microsoft C++'s decorated names, as PDB public symbols record them: ?name@scope@outer@@ followed by the type,
    // which is not read. Names that refer back to an earlier name by a digit, template names and the special names
    // of constructors, destructors and operators are read; others are kept as recorded.
    private static class Microsoft
    {
        public static string? Decode(string symbol)
        {
            int at = 1;
            var names = new List<string>();
            string? first = SpecialName(symbol, ref at);
            var parts = new List<string>();
            if (first is null)
            {
                parts.Add(Fragment(symbol, ref at, names) ?? throw new FormatException());
            }

            while (at < symbol.Length && symbol[at] != '@')
            {
                parts.Add(Fragment(symbol, ref at, names) ?? throw new FormatException());
            }

            if (at >= symbol.Length || parts.Count == 0 && first is null)
            {
                return null;
            }

            parts.Reverse();
            string scope = string.Join("::", parts);
            string className = parts.Count > 0 ? Plain(parts[^1]) : string.Empty;
            return first switch
            {
                null => scope,
                "ctor" => parts.Count > 0 ? $"{scope}::{className}" : null,
                "dtor" => parts.Count > 0 ? $"{scope}::~{className}" : null,
                _ => parts.Count > 0 ? $"{scope}::{first}" : first,
            };
        }

        private static string? SpecialName(string symbol, ref int at)
        {
            if (symbol.Length < at + 2 || symbol[at] != '?' || symbol[at + 1] == '$')
            {
                return null;
            }

            string code = symbol[at + 1] == '_' && symbol.Length > at + 2 ? symbol.Substring(at + 1, 2) : symbol.Substring(at + 1, 1);
            string? name = code switch
            {
                "0" => "ctor",
                "1" => "dtor",
                "2" => "operator new",
                "3" => "operator delete",
                "4" => "operator=",
                "5" => "operator>>",
                "6" => "operator<<",
                "7" => "operator!",
                "8" => "operator==",
                "9" => "operator!=",
                "A" => "operator[]",
                "C" => "operator->",
                "D" => "operator*",
                "E" => "operator++",
                "F" => "operator--",
                "G" => "operator-",
                "H" => "operator+",
                "I" => "operator&",
                "J" => "operator->*",
                "K" => "operator/",
                "L" => "operator%",
                "M" => "operator<",
                "N" => "operator<=",
                "O" => "operator>",
                "P" => "operator>=",
                "Q" => "operator,",
                "R" => "operator()",
                "S" => "operator~",
                "T" => "operator^",
                "U" => "operator|",
                "V" => "operator&&",
                "W" => "operator||",
                "X" => "operator*=",
                "Y" => "operator+=",
                "Z" => "operator-=",
                "_0" => "operator/=",
                "_1" => "operator%=",
                "_2" => "operator>>=",
                "_3" => "operator<<=",
                "_4" => "operator&=",
                "_5" => "operator|=",
                "_6" => "operator^=",
                "_U" => "operator new[]",
                "_V" => "operator delete[]",
                "_G" => "`scalar deleting dtor'",
                "_E" => "`vector deleting dtor'",
                _ => null,
            };
            if (name is null)
            {
                throw new FormatException();
            }

            at += 1 + code.Length;
            return name;
        }

        // One name of the scope: a plain name ended by @, a template name, or a digit that refers to an earlier name.
        private static string? Fragment(string symbol, ref int at, List<string> names)
        {
            char c = symbol[at];
            if (char.IsAsciiDigit(c))
            {
                at++;
                return c - '0' < names.Count ? names[c - '0'] : null;
            }

            if (c == '?' && at + 1 < symbol.Length && symbol[at + 1] == '$')
            {
                // A template: ?$name@ then its arguments up to the @ that ends them, at depth zero.
                at += 2;
                int end = symbol.IndexOf('@', at);
                if (end < 0)
                {
                    return null;
                }

                string name = symbol[at..end] + "<…>";
                at = end + 1;
                at = SkipTemplateArguments(symbol, at);
                if (names.Count < 10)
                {
                    names.Add(name);
                }

                return name;
            }

            if (c == '?' && at + 1 < symbol.Length && symbol[at + 1] == 'A')
            {
                int close = symbol.IndexOf('@', at);
                if (close < 0)
                {
                    return null;
                }

                at = close + 1;
                const string Anonymous = "`anonymous namespace'";
                if (names.Count < 10)
                {
                    names.Add(Anonymous);
                }

                return Anonymous;
            }

            if (c == '?')
            {
                return null; // A nested special name, as of a function's local scope.
            }

            int stop = symbol.IndexOf('@', at);
            if (stop <= at)
            {
                return null;
            }

            string plain = symbol[at..stop];
            at = stop + 1;
            if (names.Count < 10)
            {
                names.Add(plain);
            }

            return plain;
        }

        // Template arguments: the common types and integers; anything else is not read, and the name is kept as recorded.
        private static int SkipTemplateArguments(string symbol, int at)
        {
            while (Char(symbol, at) != '@')
            {
                at = SkipArgument(symbol, at);
            }

            return at + 1;
        }

        private static int SkipArgument(string symbol, int at)
        {
            char c = Char(symbol, at);
            switch (c)
            {
                case 'C' or 'D' or 'E' or 'F' or 'G' or 'H' or 'I' or 'J' or 'K' or 'M' or 'N' or 'O' or 'X':
                    return at + 1;
                case '_' when Char(symbol, at + 1) is 'J' or 'K' or 'N' or 'W' or 'S' or 'U' or 'Q':
                    return at + 2;
                case >= '0' and <= '9':
                    return at + 1; // A type named earlier.
                case 'V' or 'U' or 'T':
                    return SkipQualifiedName(symbol, at + 1);
                case 'W' when Char(symbol, at + 1) == '4':
                    return SkipQualifiedName(symbol, at + 2);
                case 'P' or 'Q' or 'R' or 'S' or 'A' or 'B':
                    at++;
                    if (Char(symbol, at) == 'E')
                    {
                        at++; // __ptr64
                    }

                    return Char(symbol, at) is 'A' or 'B' or 'C' or 'D' ? SkipArgument(symbol, at + 1) : throw new FormatException();
                case '$' when Char(symbol, at + 1) == '0':
                    return SkipNumber(symbol, at + 2);
                default:
                    throw new FormatException();
            }
        }

        // A number: a digit for 1 to 10, else hex digits written A to P and ended by @; ? before it makes it negative.
        private static int SkipNumber(string symbol, int at)
        {
            if (Char(symbol, at) == '?')
            {
                at++;
            }

            if (char.IsAsciiDigit(Char(symbol, at)))
            {
                return at + 1;
            }

            while (Char(symbol, at) is >= 'A' and <= 'P')
            {
                at++;
            }

            return Char(symbol, at) == '@' ? at + 1 : throw new FormatException();
        }

        private static int SkipQualifiedName(string symbol, int at)
        {
            while (Char(symbol, at) != '@')
            {
                if (char.IsAsciiDigit(Char(symbol, at)))
                {
                    at++;
                    continue;
                }

                if (Char(symbol, at) == '?' && Char(symbol, at + 1) == '$')
                {
                    int nameEnd = symbol.IndexOf('@', at);
                    at = nameEnd < 0 ? throw new FormatException() : SkipTemplateArguments(symbol, nameEnd + 1);
                    continue;
                }

                int end = symbol.IndexOf('@', at);
                at = end <= at ? throw new FormatException() : end + 1;
            }

            return at + 1;
        }

        private static char Char(string symbol, int at) => at < symbol.Length ? symbol[at] : throw new FormatException();

        private static string Plain(string name) => name.EndsWith("<…>", StringComparison.Ordinal) ? name[..^3] : name;
    }
}
