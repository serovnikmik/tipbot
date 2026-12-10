using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

internal static class AssemblyPathInspection
{
    private static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: AssemblyPathInspection <assembly> <substring> [substring ...]");
            return 2;
        }

        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(args[0])));
        using (var assembly = AssemblyDefinition.ReadAssembly(args[0], new ReaderParameters
        {
            AssemblyResolver = resolver,
            InMemory = true,
            ReadSymbols = false
        }))
        {
            foreach (var type in assembly.MainModule.GetTypes())
            {
                bool typeMatch = args.Skip(1).Any(term => term.StartsWith("type=", StringComparison.Ordinal)
                    ? type.FullName == term.Substring(5)
                    : type.FullName.IndexOf(term, StringComparison.Ordinal) >= 0);
                var memberTerms = args.Skip(1).Where(term => !term.StartsWith("type=", StringComparison.Ordinal)).ToArray();
                var methods = type.Methods.Where(method => memberTerms.Any(term =>
                    method.Name.IndexOf(term, StringComparison.Ordinal) >= 0
                    || method.FullName.IndexOf(term, StringComparison.Ordinal) >= 0)).ToArray();
                var fields = type.Fields.Where(field => memberTerms.Any(term =>
                    field.Name.IndexOf(term, StringComparison.Ordinal) >= 0
                    || field.FullName.IndexOf(term, StringComparison.Ordinal) >= 0)).ToArray();
                if (!typeMatch && methods.Length == 0 && fields.Length == 0)
                    continue;

                Console.WriteLine("TYPE " + type.FullName + " : " + type.BaseType);
                foreach (var field in type.Fields)
                    Console.WriteLine("  FIELD " + field.Attributes + " " + field.FieldType.FullName + " " + field.Name);
                foreach (var property in type.Properties)
                    Console.WriteLine("  PROPERTY " + property.PropertyType.FullName + " " + property.Name);
                foreach (var method in type.Methods)
                {
                    Console.WriteLine("  METHOD " + method.Attributes + " " + method.FullName);
                    if (!typeMatch && !methods.Contains(method)) continue;
                    if (!method.HasBody) continue;
                    foreach (var instruction in method.Body.Instructions)
                        Console.WriteLine("    " + instruction.Offset.ToString("X4") + " " + instruction.OpCode + " " + Format(instruction.Operand));
                }
            }
        }
        return 0;
    }

    private static string Format(object operand)
    {
        if (operand == null) return "";
        if (operand is Instruction) return "IL_" + ((Instruction)operand).Offset.ToString("X4");
        if (operand is Instruction[]) return string.Join(", ", ((Instruction[])operand).Select(i => "IL_" + i.Offset.ToString("X4")));
        if (operand is string) return "\"" + ((string)operand).Replace("\r", "\\r").Replace("\n", "\\n") + "\"";
        return operand.ToString();
    }
}
