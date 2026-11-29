using System;
using System.IO;
using System.Reflection;

internal static class ScavConfigurationVerification
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;

    private static int Main(string[] args)
    {
        try
        {
            string lab = Path.GetFullPath(args[0]), client = Path.GetFullPath(args[1]);
            string[] search = { Path.GetDirectoryName(client), Path.Combine(lab, "BepInEx", "core"),
                Path.Combine(lab, "EscapeFromTarkov_Data", "Managed") };
            AppDomain.CurrentDomain.AssemblyResolve += (sender, request) =>
            {
                string file = new AssemblyName(request.Name).Name + ".dll";
                foreach (string directory in search)
                    if (File.Exists(Path.Combine(directory, file))) return Assembly.LoadFrom(Path.Combine(directory, file));
                return null;
            };
            var configType = Assembly.LoadFrom(Path.Combine(search[1], "BepInEx.dll"))
                .GetType("BepInEx.Configuration.ConfigFile", true);
            object config = Activator.CreateInstance(configType, new object[] { Path.Combine(args[2], "scav-test.cfg"), false });
            var type = Assembly.LoadFrom(client).GetType("TarkovSurvival.Client.NativeScavReplenishmentPrototype", true);
            object prototype = Activator.CreateInstance(type, Fields, null, new[] { config, null, null }, null);
            var epoch = type.GetField("epoch", Fields);
            Check(epoch != null && (long)epoch.GetValue(prototype) == 0, "New configuration must not invalidate a nonexistent attempt.");
            var enabled = type.GetField("enabled", Fields).GetValue(prototype);
            var value = enabled.GetType().GetProperty("Value");
            Check(!(bool)value.GetValue(enabled), "The native prototype must default to disabled.");
            Check(type.GetField("hooks", Fields).GetValue(prototype) == null, "Construction must not install native hooks.");
            long preparedEpoch = (long)epoch.GetValue(prototype);
            value.SetValue(enabled, true);
            value.SetValue(enabled, false);
            Check((long)epoch.GetValue(prototype) > preparedEpoch,
                "A disable/re-enable cycle must invalidate prepared work even without a game Tick.");
            foreach (string name in new[] { "interval", "limit", "minimum", "maximum" })
            {
                var entry = type.GetField(name, Fields).GetValue(prototype);
                var property = entry.GetType().GetProperty("Value");
                object prior = property.GetValue(entry);
                long before = (long)epoch.GetValue(prototype);
                object changed = prior is int ? (object)((int)prior + 1) : (float)prior + 1;
                property.SetValue(entry, changed);
                property.SetValue(entry, prior);
                Check((long)epoch.GetValue(prototype) > before, "Changing then restoring " + name + " must invalidate prepared work.");
            }
            configType.GetMethod("Save").Invoke(config, null);
            Check(File.Exists(Path.Combine(args[2], "scav-test.cfg")), "The installed loader must persist the QA configuration.");
            ((IDisposable)prototype).Dispose();
            long afterDispose = (long)epoch.GetValue(prototype);
            value.SetValue(enabled, true);
            Check((long)epoch.GetValue(prototype) == afterDispose, "Disposal must unsubscribe from the shared configuration.");
            Console.WriteLine("PASS: actual BepInEx config defaults, hook-free construction, toggle/restored-policy invalidation and subscription cleanup.");
            Console.WriteLine("This configuration suite launches no game and verifies no native spawning or cancellation. Separate live results are recorded in MODLOG.md.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}
