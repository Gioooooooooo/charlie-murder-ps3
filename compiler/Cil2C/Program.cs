using System.Diagnostics;

namespace Cil2C;

public static class Program
{
    const string Usage =
@"cil2c - ahead-of-time compiler from CIL to C99

usage: cil2c -o <out.c> <program.dll> [<library.dll> ...] <corlib.dll>
       cil2c --link-report [--md <out.md>] <program.exe> <library.dll> ...

  --include <file.h>   add #include ""file.h"" to the generated C (after cil_runtime.h), for the
                       prototypes of C functions bound with [RuntimeImport] outside runtime/
  --split <n>          write <out>.h, <out>_data.c and n files <out>_NN.c with the method bodies
                       instead of one file (-o names the base path, without .c), so the C compiler
                       can build them in parallel
  --warm-up <n>        call every method with more than n characters of C once before the program
                       starts; it returns at once. For a browser, which compiles a function at its
                       first call: the long ones would hold up a frame

  The first assembly must have an entry point. All assemblies are compiled as one
  program; type references are resolved by name across all of them, so the
  program's references to System.Runtime / System.Console / mscorlib bind to the
  cil2c corlib (runtime/corlib). Compile the result with the C runtime in runtime/.";

    public static int Main(string[] argv)
    {
        string output = null, md = null;
        bool linkReport = false;
        int split = 0, warmUp = -1;
        var includes = new List<string>();
        var inputs = new List<string>();
        for (int i = 0; i < argv.Length; i++)
        {
            if (argv[i] == "-o" && i + 1 < argv.Length) output = argv[++i];
            else if (argv[i] == "--md" && i + 1 < argv.Length) md = argv[++i];
            else if (argv[i] == "--link-report") linkReport = true;
            else if (argv[i] == "--include" && i + 1 < argv.Length) includes.Add(argv[++i]);
            else if (argv[i] == "--split" && i + 1 < argv.Length) split = int.Parse(argv[++i]);
            else if (argv[i] == "--warm-up" && i + 1 < argv.Length) warmUp = int.Parse(argv[++i]);
            else if (argv[i] is "-h" or "--help") { Console.WriteLine(Usage); return 0; }
            else inputs.Add(argv[i]);
        }
        if (linkReport)
        {
            if (inputs.Count < 2) { Console.Error.WriteLine(Usage); return 2; }
            try { return LinkReport.Run(inputs[0], inputs.Skip(1).ToList(), md); }
            catch (CompileError e) { Console.Error.WriteLine("cil2c: error: " + e.Message); return 1; }
        }
        if (output == null || inputs.Count == 0) { Console.Error.WriteLine(Usage); return 2; }

        var sw = Stopwatch.StartNew();
        try
        {
            var ts = new TypeSystem(inputs);
            var c = new Compiler(ts);
            c.ExtraIncludes.AddRange(includes);
            c.Split = split > 0;
            c.WarmUp = warmUp;
            c.Run();
            if (split > 0)
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(output));
                string bn = Path.GetFileName(output);
                if (bn.EndsWith(".c")) bn = bn.Substring(0, bn.Length - 2);
                Directory.CreateDirectory(dir);
                var files = c.EmitFiles(inputs, bn, split);
                foreach (var (name, text) in files) File.WriteAllText(Path.Combine(dir, name), text);
                Console.Error.WriteLine($"cil2c: {c.MethodCount} methods, {c.TypeCount} type descriptors -> {files.Count} files {Path.Combine(dir, bn)}* ({sw.ElapsedMilliseconds} ms)");
            }
            else
            {
                var text = c.EmitProgram(inputs);
                File.WriteAllText(output, text);
                Console.Error.WriteLine($"cil2c: {c.MethodCount} methods, {c.TypeCount} type descriptors -> {output} ({sw.ElapsedMilliseconds} ms)");
            }
            return 0;
        }
        catch (CompileError e)
        {
            Console.Error.WriteLine("cil2c: error: " + e.Message);
            return 1;
        }
    }
}
