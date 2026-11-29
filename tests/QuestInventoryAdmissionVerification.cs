using System;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;

internal static class QuestInventoryAdmissionVerification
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
                {
                    string file = Path.Combine(directory, new AssemblyName(request.Name).Name + ".dll");
                    if (File.Exists(file)) return Assembly.LoadFrom(file);
                }
                return null;
            };
            var type = Assembly.LoadFrom(client).GetType("TarkovSurvival.Client.NativeQuestInventoryPrototype", true);
            var profileType = type.GetMethod("CaptureIfQa", BindingFlags.Static | BindingFlags.NonPublic).GetParameters()[0].ParameterType;
            var ordinary = FormatterServices.GetUninitializedObject(profileType);
            var infoField = profileType.GetField("Info");
            var info = FormatterServices.GetUninitializedObject(infoField.FieldType);
            infoField.FieldType.GetField("Nickname").SetValue(info, "OrdinaryProfile");
            infoField.SetValue(ordinary, info);
            var candidate = FormatterServices.GetUninitializedObject(profileType);
            var candidateInfo = FormatterServices.GetUninitializedObject(infoField.FieldType);
            infoField.FieldType.GetField("Nickname").SetValue(candidateInfo, "SurvQaAdmissionOnly");
            var side = infoField.FieldType.GetField("_side", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            side.SetValue(candidateInfo, Enum.Parse(side.FieldType, "Usec"));
            infoField.SetValue(candidate, candidateInfo);
            var pickup = type.Assembly.GetType("TarkovSurvival.Client.NativeQuestPickupCheckpoint", true)
                .GetMethod("BeforeTransaction", BindingFlags.Static | BindingFlags.NonPublic);
            var controllerType = pickup.GetParameters()[0].ParameterType.Assembly.GetType("EFT.InventoryLogic.InventoryController", true);
            Func<object, object> controllerFor = profile =>
            {
                var controller = FormatterServices.GetUninitializedObject(controllerType);
                for (var current = controllerType; current != null; current = current.BaseType)
                    foreach (var field in current.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                        if (field.FieldType.IsInstanceOfType(profile)) field.SetValue(controller, profile);
                if (!ReferenceEquals(controllerType.GetProperty("Profile").GetValue(controller, null), profile))
                    throw new Exception("Admission fixture did not bind the managed profile field.");
                return controller;
            };
            var ordinaryController = controllerFor(ordinary);
            var candidateController = controllerFor(candidate);
            var availability = type.Assembly.GetType("TarkovSurvival.Client.NativeQuestAvailabilityClient", true)
                .GetMethod("RequireCurrent", BindingFlags.Static | BindingFlags.NonPublic);
            Action verify = () =>
            {
                bool availabilityDenied = false;
                try { availability.Invoke(null, new object[3]); }
                catch (TargetInvocationException error)
                { availabilityDenied = error.InnerException is InvalidOperationException && error.InnerException.Message == "Quest availability requires the Unity main thread."; }
                if (!availabilityDenied) throw new Exception("Availability transport crossed native admission outside Unity.");
                foreach (var controller in new[] { null, ordinaryController, candidateController })
                {
                    var arguments = new[] { controller, null, null };
                    pickup.Invoke(null, arguments);
                    if (arguments[2] != null) throw new Exception("Pickup admission replaced a callback outside Unity.");
                }
                foreach (string name in new[] { "Capture", "PrepareDetached", "BindPreparedDetached" })
                {
                    var method = type.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic);
                    bool denied = false;
                    try { method.Invoke(null, new object[method.GetParameters().Length]); }
                    catch (TargetInvocationException error)
                    { denied = error.InnerException is InvalidOperationException && error.InnerException.Message == "Native quest inventory requires the Unity main thread."; }
                    if (!denied) throw new Exception(name + " crossed native quest admission outside Unity.");
                }
                foreach (string name in new[] { "CaptureIfQa", "HandInItemsIfQa", "RestoreBeforePlayerCreate", "VerifyArrival" })
                {
                    var method = type.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic);
                    if (method.Invoke(null, new object[method.GetParameters().Length]) != null)
                        throw new Exception(name + " admitted an absent QA profile.");
                    var arguments = new object[method.GetParameters().Length]; arguments[0] = ordinary;
                    if (method.Invoke(null, arguments) != null)
                        throw new Exception(name + " admitted an ordinary profile.");
                    arguments[0] = candidate;
                    bool denied = false;
                    try { method.Invoke(null, arguments); }
                    catch (TargetInvocationException error)
                    { denied = error.InnerException is InvalidOperationException && error.InnerException.Message == "Native quest inventory requires the Unity main thread."; }
                    if (!denied) throw new Exception(name + " accessed native state outside Unity for a QA candidate.");
                }
            };
            SynchronizationContext.SetSynchronizationContext(null); verify();
            SynchronizationContext.SetSynchronizationContext(new SynchronizationContext()); verify();
            Exception failure = null;
            var background = new Thread(() => { try { verify(); } catch (Exception error) { failure = error; } });
            background.Start(); background.Join();
            if (failure != null) throw failure;
            Console.WriteLine("PASS: compiled QA quest capture/preparation/binding rejects missing, ordinary and background synchronization contexts before profile or item-factory access.");
            Console.WriteLine("PASS: lifecycle and field hand-in wrappers skip ordinary profiles and guard QA candidates before native singleton access in all three contexts.");
            Console.WriteLine("PASS: pickup checkpoint hook skips absent and ordinary controllers and background QA candidates without native singleton access or callback replacement.");
            Console.WriteLine("PASS: availability transport rejects missing/ordinary/background synchronization contexts before world, session or HTTP access.");
            Console.WriteLine("This admission test captures, reconstructs and rebinds no native tree. Native engine results are recorded separately in MODLOG.md.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
