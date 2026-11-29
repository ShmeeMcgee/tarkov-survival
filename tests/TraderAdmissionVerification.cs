using System;
using System.IO;
using System.Reflection;
using System.Threading;

internal static class TraderAdmissionVerification
{
    private static int Main(string[] args)
    {
        try
        {
            string client = Path.GetFullPath(args[1]);
            string[] search = { Path.GetDirectoryName(client), Path.Combine(args[0], "BepInEx", "core"),
                Path.Combine(args[0], "EscapeFromTarkov_Data", "Managed"), Path.Combine(args[0], "BepInEx", "plugins", "spt") };
            AppDomain.CurrentDomain.AssemblyResolve += (sender, request) =>
            {
                string name = new AssemblyName(request.Name).Name + ".dll";
                foreach (string directory in search)
                    if (File.Exists(Path.Combine(directory, name))) return Assembly.LoadFrom(Path.Combine(directory, name));
                return null;
            };
            var type = Assembly.LoadFrom(client).GetType("TarkovSurvival.Client.NativeTraderPurchasePrototype", true);
            var execute = type.GetMethod("Execute", BindingFlags.Static | BindingFlags.NonPublic);
            Action verify = () =>
            {
                bool contactRead = false;
                var call = new object[] { null, null, null, null, 1, null, 3600L, null, null,
                    (Func<bool>)(() => { contactRead = true; return true; }), null };
                object outcome = execute.Invoke(null, call);
                var fields = BindingFlags.Instance | BindingFlags.NonPublic;
                if (outcome == null || contactRead || (bool)outcome.GetType().GetField("Published", fields).GetValue(outcome) ||
                    (bool)outcome.GetType().GetField("EventsCompleted", fields).GetValue(outcome) ||
                    (string)outcome.GetType().GetField("Error", fields).GetValue(outcome) != "Native purchase requires the Unity main thread.")
                    throw new InvalidOperationException("The adapter crossed native admission outside the Unity thread.");
            };
            SynchronizationContext.SetSynchronizationContext(null); verify();
            SynchronizationContext.SetSynchronizationContext(new SynchronizationContext()); verify();
            Exception backgroundFailure = null;
            var thread = new Thread(() => { try { verify(); } catch (Exception error) { backgroundFailure = error; } });
            thread.Start(); thread.Join();
            if (backgroundFailure != null) throw backgroundFailure;
            var fetch = type.Assembly.GetType("TarkovSurvival.Client.NativeTraderCatalogClient", true).GetMethod("Fetch", BindingFlags.Static | BindingFlags.NonPublic);
            var deniedFetch = (System.Threading.Tasks.Task)fetch.Invoke(null, new object[] { null, null, null, CancellationToken.None });
            bool denied = false;
            try { deniedFetch.GetAwaiter().GetResult(); }
            catch (InvalidOperationException error) { denied = error.Message == "Native purchase requires the Unity main thread."; }
            if (!denied) throw new InvalidOperationException("Catalog transport crossed admission outside Unity.");
            var coordinator = type.Assembly.GetType("TarkovSurvival.Client.NativeTraderPurchaseCoordinator", true);
            denied = false;
            try { Activator.CreateInstance(coordinator, BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { null, null, null, null, null }, null); }
            catch (TargetInvocationException error) { denied = error.InnerException is InvalidOperationException && error.InnerException.Message == "Native purchase requires the Unity main thread."; }
            if (!denied) throw new InvalidOperationException("Purchase coordinator crossed admission outside Unity.");
            foreach (string adapter in new[] { "NativeTraderPurchasePrototype", "NativeTransitAccess" })
            {
            var fault = type.Assembly.GetType("TarkovSurvival.Client." + adapter, true).GetField("faulted", BindingFlags.Static | BindingFlags.NonPublic);
            fault.SetValue(null, true);
            try
            {
                var restore = type.Assembly.GetType("TarkovSurvival.Client.NativeCheckpointRestore", true);
                if ((bool)restore.GetMethod("CanCheckpoint", BindingFlags.Static | BindingFlags.Public).Invoke(null, new object[] { null }))
                    throw new InvalidOperationException("An uncertain native purchase still permits checkpoints.");
                var checkpoint = type.Assembly.GetType("TarkovSurvival.Client.NativeCheckpointProbe", true);
                denied = false;
                try { checkpoint.GetMethod("OpenStore", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { null }); }
                catch (TargetInvocationException error) { denied = error.InnerException is InvalidOperationException && error.InnerException.Message.StartsWith("A native transaction requires recovery.", StringComparison.Ordinal); }
                if (!denied) throw new InvalidOperationException("A faulted purchase reached campaign files before recovery.");
            }
            finally { fault.SetValue(null, false); }
            }
            Console.WriteLine("PASS: compiled native purchase adapter rejects missing/ordinary/background synchronization contexts; catalog transport and coordinator also reject admission before HTTP/contact/inventory access.");
            Console.WriteLine("This admission test mutates no game/profile/inventory and does not execute native payment, placement, rollback or events. Live results are recorded separately in MODLOG.md.");
            Console.WriteLine("PASS: simulated fatal purchase and transit states each block checkpoint eligibility and campaign-store access before filesystem calls.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
