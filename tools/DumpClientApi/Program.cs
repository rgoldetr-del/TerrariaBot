using System; using System.Linq; using Mono.Cecil;
var mod = ModuleDefinition.ReadModule(args[0]);
string[] want = { "Terraria.Main","Terraria.Player","Terraria.NetMessage","Terraria.MessageBuffer","Terraria.NPC","Terraria.Item","Terraria.Projectile" };
foreach (var t in mod.Types.Where(t => want.Contains(t.FullName))) {
    Console.WriteLine($"## {t.FullName}");
    foreach (var f in t.Fields)     Console.WriteLine($"- field {f.Name} : {f.FieldType}");
    foreach (var p in t.Properties) Console.WriteLine($"- prop {p.Name} : {p.PropertyType}");
    foreach (var m in t.Methods)    Console.WriteLine($"- method {m.Name}({string.Join(", ", m.Parameters.Select(p => p.ParameterType + " " + p.Name))}) : {m.ReturnType}");
    Console.WriteLine();
}