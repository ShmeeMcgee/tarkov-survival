using System;
using System.IO;
using System.Reflection;

internal static class ShopConfigurationVerification
{
    private static int Main(string[] args)
    {
        try
        {
            string client = Path.GetFullPath(args[1]);
            string[] directories = { Path.GetDirectoryName(client), Path.Combine(args[0], "BepInEx", "core"),
                Path.Combine(args[0], "EscapeFromTarkov_Data", "Managed") };
            AppDomain.CurrentDomain.AssemblyResolve += (sender, request) =>
            {
                foreach (string directory in directories)
                { string path = Path.Combine(directory, new AssemblyName(request.Name).Name + ".dll"); if (File.Exists(path)) return Assembly.LoadFrom(path); }
                return null;
            };
            var configType = Assembly.LoadFrom(Path.Combine(directories[1], "BepInEx.dll")).GetType("BepInEx.Configuration.ConfigFile", true);
            object config = Activator.CreateInstance(configType, new object[] { Path.Combine(args[2], "shop-test.cfg"), false });
            var type = Assembly.LoadFrom(client).GetType("TarkovSurvival.Client.NativeTraderShop", true);
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            object shop = Activator.CreateInstance(type, flags, null, new[] { config, null, null, null }, null);
            var enabled = type.GetField("enabled", flags).GetValue(shop);
            var value = enabled.GetType().GetProperty("Value");
            if (!(bool)value.GetValue(enabled)) throw new Exception("Field supplies did not default on.");
            foreach (bool setting in new[] { false, true, false })
            {
                value.SetValue(enabled, setting);
                if ((bool)type.GetMethod("AvailableFor", flags).Invoke(shop, new object[] { null }) ||
                    (bool)type.GetMethod("TryOpen", flags).Invoke(shop, new object[] { null, null }))
                    throw new Exception("Shop admitted a missing actor/contact.");
            }
            var epoch = type.GetField("settingsEpoch", flags);
            if ((long)epoch.GetValue(shop) < 2) throw new Exception("Toggle/restored configuration did not invalidate old requests.");
            if (type.GetField("input", flags).GetValue(shop) != null || type.GetField("coordinator", flags).GetValue(shop) != null)
                throw new Exception("Denied opens allocated native input or a purchase coordinator.");
            ((IDisposable)shop).Dispose();
            long disposedEpoch = (long)epoch.GetValue(shop);
            value.SetValue(enabled, true);
            if ((long)epoch.GetValue(shop) != disposedEpoch) throw new Exception("Disposed shop retained configuration subscriptions.");
            Console.WriteLine("PASS: field supplies default on; actual loader configuration rejects missing scopes without native allocation, invalidates toggled requests and unsubscribes on disposal.");
            Console.WriteLine("This configuration test executes no game, profile, input node, HTTP request or purchase. Live GUI results are recorded separately in MODLOG.md.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
