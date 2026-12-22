using System;
using System.Linq;
using Mono.Cecil;
if (args[0] == "test")
{
    try
    {
        var a = System.Reflection.Assembly.LoadFrom(args[1]);
        Console.WriteLine("loaded " + a.FullName + " types " + a.GetTypes().Length);
        var t = a.GetType("Newtonsoft.Json.JsonConvert");
        var m = t.GetMethod("SerializeObject", new[] { typeof(object) });
        Console.WriteLine(m.Invoke(null, new object[] { new { A = 1 } }));
    }
    catch (Exception e) { Console.WriteLine(e); }
    return;
}
var input = args[0]; var output = args[1]; var name = args[2];
var asm = AssemblyDefinition.ReadAssembly(input);
asm.Name.Name = name;
asm.Name.HasPublicKey = false;
asm.Name.PublicKey = new byte[0];
asm.Name.PublicKeyToken = new byte[0];
asm.Name.Attributes &= ~AssemblyAttributes.PublicKey;
asm.MainModule.Name = name + ".dll";
asm.MainModule.Attributes &= ~ModuleAttributes.StrongNameSigned;
foreach (var attr in asm.CustomAttributes.Where(a => a.AttributeType.Name == "InternalsVisibleToAttribute").ToList()) asm.CustomAttributes.Remove(attr);
asm.Write(output);
Console.WriteLine("ok " + output);
