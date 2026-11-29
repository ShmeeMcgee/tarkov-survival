using System;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;

internal static class TransitAdmissionVerification
{
    private static int Main(string[] args)
    {
        try
        {
            string client = Path.GetFullPath(args[1]);
            string[] paths = { Path.GetDirectoryName(client), Path.Combine(args[0], "BepInEx", "core"),
                Path.Combine(args[0], "EscapeFromTarkov_Data", "Managed") };
            AppDomain.CurrentDomain.AssemblyResolve += (sender, request) =>
            {
                foreach (string directory in paths)
                { string file = Path.Combine(directory, new AssemblyName(request.Name).Name + ".dll"); if (File.Exists(file)) return Assembly.LoadFrom(file); }
                return null;
            };
            var type = Assembly.LoadFrom(client).GetType("TarkovSurvival.Client.NativeContinue", true);
            var flags = BindingFlags.Static | BindingFlags.NonPublic;
            var hook = type.GetMethod("BeforeResumeEntryCheck", flags);
            var driver = type.GetField("homeReturnDriver", flags);
            object instance = Activator.CreateInstance(type, new object[] { null });
            var operationType = hook.GetParameters()[0].ParameterType;
            object operation = FormatterServices.GetUninitializedObject(operationType);
            try
            {
                foreach (object active in new[] { null, instance })
                {
                    driver.SetValue(null, active);
                    foreach (bool starting in new[] { false, true })
                    {
                        type.GetField("starting", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(instance, starting);
                        foreach (object candidate in new[] { null, operation })
                        {
                            var call = new object[] { candidate, false };
                            if (!(bool)hook.Invoke(null, call) || (bool)call[1])
                                throw new Exception("Unscoped or missing menu operation bypassed native entry checks.");
                        }
                    }
                }
                var admissionType = type.GetNestedType("ResumeEntryAdmission", BindingFlags.NonPublic);
                object admission = Activator.CreateInstance(admissionType, true);
                admissionType.GetField("Operation", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(admission, FormatterServices.GetUninitializedObject(operationType));
                type.GetField("resumeAdmission", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(instance, admission);
                var foreign = new object[] { operation, false };
                if (!(bool)hook.Invoke(null, foreign) || (bool)foreign[1])
                    throw new Exception("A different menu operation reused a saved-world admission.");
            }
            finally { driver.SetValue(null, null); }
            var accessType = type.Assembly.GetType("TarkovSurvival.Client.NativeTransitAccess", true);
            if (!(bool)accessType.GetMethod("BeforeStartupKeyCost", flags).Invoke(null, new object[] { null, null, null }))
                throw new Exception("An unscoped startup key removal was intercepted.");
            var rewrite = accessType.GetMethod("ReplaceNativeEntryCheck", flags);
            var bridge = accessType.GetMethod("ReadAccessForDispatch", flags);
            var native = operationType.Assembly.GetType("EFT.ClientTransitController", true).GetMethod("TryGetAccessToLocation");
            var instructionType = Assembly.LoadFrom(Path.Combine(paths[1], "0Harmony.dll")).GetType("HarmonyLib.CodeInstruction", true);
            if ((bridge.MethodImplementationFlags & MethodImplAttributes.NoInlining) == 0 ||
                !bridge.IsStatic || bridge.GetParameters().Length != native.GetParameters().Length + 1)
                throw new Exception("The committed-entry bridge can be inlined or has an incompatible stack signature.");
            foreach (int count in new[] { 0, 1, 2 })
            {
                var instructions = Array.CreateInstance(instructionType, count);
                for (int index = 0; index < count; index++)
                    instructions.SetValue(Activator.CreateInstance(instructionType, new object[] { OpCodes.Call, native }), index);
                bool rejected = false;
                try
                {
                    rewrite.Invoke(null, new object[] { instructions });
                    if (count == 1 && !Equals(instructionType.GetField("operand").GetValue(instructions.GetValue(0)), bridge))
                        throw new Exception("The native caller was not redirected to committed entry admission.");
                }
                catch (TargetInvocationException error) { rejected = error.InnerException is InvalidOperationException; }
                if (rejected != (count != 1)) throw new Exception("An unexpected native access-call count was accepted.");
            }
            Console.WriteLine("PASS: compiled saved-world admission preserves native entry checks outside an exact active menu-operation scope; no game/profile was touched.");
            Console.WriteLine("PASS: actual Harmony instruction rewrite replaces exactly one native access query with a non-inlined, stack-compatible bridge and rejects unsupported caller shapes.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
