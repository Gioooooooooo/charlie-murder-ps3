// Strings and StringBuilder: concat (incl. Roslyn's span-based string+char lowering),
// equality, indexing, searching, Substring/Replace/Split/Join/Trim/Pad, composite
// formatting and interpolation (DefaultInterpolatedStringHandler), number formats.
using System;
using System.Text;

class Program
{
    static void Main()
    {
        string s = "Hello, World";
        Console.WriteLine(s.Length + " " + s[0] + s[7] + " " + s.Substring(7) + " " + s.Substring(0, 5));
        Console.WriteLine(s.IndexOf('o') + " " + s.IndexOf("World") + " " + s.IndexOf('o', 5) + " " + s.LastIndexOf('o') + " " + s.IndexOf("xyz") + " " + s.IndexOf("o", 6));
        Console.WriteLine(s.Contains("lo, W") + " " + s.StartsWith("Hell") + " " + s.EndsWith("ld") + " " + s.EndsWith("Hello"));
        Console.WriteLine(s.ToUpper() + " " + s.ToLower() + " " + s.Replace('l', 'L') + " " + s.Replace("World", "cil2c") + " " + s.Replace("l", ""));
        Console.WriteLine("[" + "  pad me \t".Trim() + "] [" + "xxabcxx".Trim('x') + "] [" + "abc".PadLeft(6) + "] [" + "abc".PadRight(6, '.') + "]");
        string[] parts = "a,b,,c".Split(',');
        Console.WriteLine(parts.Length + " " + string.Join("|", parts) + " " + "one two  three".Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Length);
        Console.WriteLine(string.Join(", ", new[] { "x", "y", "z" }) + " " + string.Concat("a", "b", "c", "d", "e") + " " + string.Concat(1, 2, 'c'));
        Console.WriteLine(s.Insert(5, "!!!") + " " + s.Remove(5) + " " + s.Remove(2, 3));
        char c = '!';
        string withChar = s + c;
        string charFirst = c + s;
        Console.WriteLine(withChar + " " + charFirst + " " + ('a' + "b") + " " + (s + 'x' + 'y'));

        string a1 = "abc", a2 = new string(new[] { 'a', 'b', 'c' });
        Console.WriteLine((a1 == a2) + " " + ReferenceEquals(a1, a2) + " " + a1.Equals(a2) + " " + a1.Equals((object)a2) + " " + (a1 != "abd") + " " + string.Equals(a1, null));
        Console.WriteLine(string.CompareOrdinal("apple", "banana") < 0);
        Console.WriteLine(string.CompareOrdinal("b", "a") > 0);
        Console.WriteLine(string.CompareOrdinal("same", "same"));
        Console.WriteLine(a1.GetHashCode() == a2.GetHashCode());
        Console.WriteLine(string.IsNullOrEmpty("") + " " + string.IsNullOrEmpty(null) + " " + string.IsNullOrEmpty(" ") + " " + string.IsNullOrWhiteSpace(" \t"));
        Console.WriteLine(new string('-', 10) + " " + "abc".ToCharArray().Length + " " + string.Empty.Length);

        Console.WriteLine(string.Format("{0} + {1} = {2}", 2, 3, 2 + 3));
        Console.WriteLine(string.Format("[{0,5}] [{0,-5}] [{1:X}] [{1:x8}] [{2:F2}] [{3:N0}] [{4:D5}]", 42, 255, 3.14159, 1234567.891, 42));
        Console.WriteLine(string.Format("{{literal}} {0}", "x"));
        Console.WriteLine("{0} {1} {2} {3}", "four", "args", "for", "WriteLine");
        int n = 7; double d = 0.125; string name = "cil2c";
        Console.WriteLine($"n={n} d={d} name={name} sum={n + d} hex={n:X2} fixed={d:F3} pad=[{name,8}] [{n,-4}]");
        Console.WriteLine($"{n} items, {(n > 5 ? "many" : "few")}, {null}{'c'}{true}");
        Console.WriteLine(255.ToString("X") + " " + 255.ToString("x4") + " " + (-5).ToString("D3") + " " + 1234.5678.ToString("F1") + " " + 0.5.ToString("F0") + " " + 1.5.ToString("F0") + " " + 2.5.ToString("F0") + " " + (-0.004).ToString("F2"));
        Console.WriteLine(1234567.0.ToString("N2") + " " + 0.1.ToString("0.00") + " " + 3.0.ToString("0.##") + " " + 3.14159.ToString("0.##") + " " + 1000000.ToString("N0") + " " + (-1234.5).ToString("N1"));
        Console.WriteLine(int.Parse("  -123 ") + " " + int.Parse("+77") + " " + double.Parse("3.5e2") + " " + long.Parse("9000000000"));
        int parsed;
        Console.WriteLine(int.TryParse("12x", out parsed) + " " + parsed + " " + int.TryParse("2147483647", out parsed) + " " + parsed + " " + int.TryParse("2147483648", out parsed));
        try { int.Parse("abc"); } catch (FormatException) { Console.WriteLine("FormatException"); }

        var sb = new StringBuilder();
        sb.Append("abc").Append(1).Append('x').Append(2.5).Append(true).Append((object)null).Append(7L);
        Console.WriteLine(sb.ToString() + " " + sb.Length);
        sb.Insert(0, ">>").Remove(2, 1).Replace('x', 'X').Replace("2.5", "two-and-a-half");
        sb[0] = '<';
        Console.WriteLine(sb + " " + sb[1] + " " + sb.Length);
        sb.Length = 3;
        sb.AppendLine("!").AppendFormat("{0}-{1}", 1, 2);
        Console.Write(sb.ToString());
        Console.WriteLine();
        var big = new StringBuilder("seed");
        for (int i = 0; i < 1000; i++) big.Append(i % 10);
        Console.WriteLine(big.Length + " " + big.ToString(1000, 4) + " " + new StringBuilder("q").Equals(new StringBuilder("q")));
        sb.Clear();
        Console.WriteLine("[" + sb + "]");

        string acc = "";
        for (int i = 0; i < 200; i++) acc += (char)('a' + i % 26);
        Console.WriteLine(acc.Length + " " + acc.Substring(190));
        foreach (char ch in "tab\tnew\nline") Console.Write((int)ch + ",");
        Console.WriteLine();
        Console.WriteLine(char.IsDigit('5') + " " + char.IsLetter('x') + " " + char.IsWhiteSpace(' ') + " " + char.ToUpper('q') + " " + char.IsUpper('Q') + " " + 'a'.CompareTo('b'));
    }
}
