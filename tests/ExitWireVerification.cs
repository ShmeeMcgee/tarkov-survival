using System;
using System.IO;
using System.Reflection;

internal static class ExitWireVerification
{
    private static int Main(string[] args)
    {
        try
        {
            string client = Path.GetFullPath(args[1]);
            string[] directories = { Path.GetDirectoryName(client), Path.Combine(args[0], "BepInEx/core"), Path.Combine(args[0], "EscapeFromTarkov_Data/Managed"), Path.Combine(args[0], "BepInEx/plugins/spt") };
            AppDomain.CurrentDomain.AssemblyResolve += (sender, request) =>
            {
                foreach (string directory in directories)
                {
                    string path = Path.Combine(directory, new AssemblyName(request.Name).Name + ".dll");
                    if (File.Exists(path)) return Assembly.LoadFrom(path);
                }
                return null;
            };
            var method = Assembly.LoadFrom(client).GetType("TarkovSurvival.Client.SurvivalExitWire", true).GetMethod("Normalize", BindingFlags.Static | BindingFlags.NonPublic);
            const string id = "aaaaaaaaaaaaaaaaaaaaaaaa";
            string original = "{\"results\":{\"profile\":{\"_id\":\"" + id + "\",\"Stats\":{\"Eft\":{\"DamageHistory\":{\"LethalDamage\":{\"Type\":0,\"Amount\":5},\"BodyParts\":{\"Head\":[{\"Type\":0,\"Amount\":5,\"SourceId\":\"source\"}]}}}},\"Inventory\":{\"Type\":17,\"durability\":42}}}}";
            Func<string, bool> admitted = value => value == id;
            string result = (string)method.Invoke(null, new object[] { original, admitted });
            Check(result == original.Replace("\"Type\":0", "\"Type\":\"0\""), "Unnamed zero retains its exact numeric identity as text; all other tokens retained");
            Check((string)method.Invoke(null, new object[] { original.Replace("\"Type\":0", "\"Type\":1"), admitted }) == original.Replace("\"Type\":0", "\"Type\":\"Undefined\""), "Known native enum gets exact name");
            Check((string)method.Invoke(null, new object[] { result, admitted }) == result, "Already compatible strings unchanged");
            Check((string)method.Invoke(null, new object[] { original, (Func<string, bool>)(value => false) }) == original, "Other identity unchanged");
            Check((string)method.Invoke(null, new object[] { original.Replace("\"Type\":0", "\"Type\":2147483647"), admitted }) == original.Replace("\"Type\":0", "\"Type\":\"2147483647\""), "Unknown values retain exact numeric text rather than discard history");
            if (args.Length == 4)
            {
                string captured = File.ReadAllText(args[2]);
                string expected = File.ReadAllText(args[3]);
                Check((string)method.Invoke(null, new object[] { captured, (Func<string, bool>)(value => value == "6afe813185e3293368e87de4") }) == expected, "Captured native QA end request reproduces exact normalized payload");
                Console.WriteLine("PASS: captured native QA end-request normalization reproduced exactly.");
            }
            Console.WriteLine("PASS: compiled EFT damage-type wire normalization changes only native damage enum tokens; identity admission, strings, unrelated inventory and unknown numeric identity preserved. No game/profile mutation.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
    private static void Check(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
}
