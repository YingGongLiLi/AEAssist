using System;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
var path = Environment.GetEnvironmentVariable("DALAMUD_DEV") ?? @"C:/Users/yhtse/AppData/Roaming/XIVLauncherCN/addon/Hooks/dev";
var dal = Assembly.LoadFrom(System.IO.Path.Combine(path, "Dalamud.dll"));
Type[] types;
try { types = dal.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray()!; }
foreach (var t in types)
{
    foreach (var p in t.GetProperties(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.DeclaredOnly))
    {
        if ((p.Name == "IsPvP" || p.Name == "IsPvPExcludingDen") && p.GetMethod != null)
        {
            Console.WriteLine($"{t.FullName}.{p.Name}");
            var body = p.GetMethod.GetMethodBody();
            if (body == null) { Console.WriteLine("  no body"); continue; }
            var il = body.GetILAsByteArray()!;
            var module = p.GetMethod.Module;
            int i = 0;
            while (i < il.Length)
            {
                int op = il[i++];
                if (op == 0x28 || op == 0x6F || op == 0x73 || op == 0x7B || op == 0x7E || op == 0x80 || op == 0x72 || op == 0xD0) // call/callvirt/newobj/ldfld/ldsfld/stsfld/ldstr/ldtoken
                {
                    int tok = BitConverter.ToInt32(il, i); i += 4;
                    try { Console.WriteLine("   " + op.ToString("X2") + " -> " + module.ResolveMember(tok, t.GetGenericArguments(), p.GetMethod.GetGenericArguments())); }
                    catch { Console.WriteLine("   " + op.ToString("X2") + " -> tok " + tok.ToString("X8")); }
                }
                else if (op == 0x28 + 0) {}
                else if (i < il.Length && (op == 0x20 || op == 0x38 || op == 0x39 || op == 0x3A || op == 0x3B || op == 0x3C || op == 0x3D || op == 0x3E || op == 0x3F || op == 0x40 || op == 0x41 || op == 0x42 || op == 0x43 || op == 0x44 || op == 0x45 || op == 0xDD || op == 0xDF || op == 0xE0)) i += 4;
                else if (op == 0xFE) { i++; }
            }
        }
    }
}
