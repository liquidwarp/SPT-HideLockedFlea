using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using NUnit.Framework;

namespace Liquidwarp.HideLockedFlea.Client.Tests;

public class PatchBindingTests
{
    // A wrapper can still resolve after the game inlines the call that drives the UI.
    [TestCase(0x195F903, 0x1938E30, "ToggleFilterWindow opens Show(RagFair)")]
    [TestCase(0x193A8AE, 0x191DB90, "Apply remembers the active rule")]
    [TestCase(0x193AA74, 0x191DB90, "Reset remembers the default rule")]
    [TestCase(0x1956653, 0x1956A90, "OfferViewList.Show binds the offer list")]
    public void Build48982StillCallsThePatchedMethod(int callRva, int targetRva, string action)
    {
        var install = Environment.GetEnvironmentVariable("HIDELOCKEDFLEA_TEST_SPT_PATH")!;
        using var stream = File.OpenRead(Path.Combine(install, "GameAssembly.dll"));
        using var image = new PEReader(stream);
        var instruction = image.GetSectionData(callRva).GetReader(0, 5);
        Assert.That(instruction.ReadByte(), Is.EqualTo(0xE8), action);
        Assert.That(callRva + 5 + instruction.ReadInt32(), Is.EqualTo(targetRva), action);
    }

    // The server also loads Harmony into NUnit. Use the client loader for the plugin and its targets.
    private sealed class ClientContext(string bep) : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName name)
        {
            foreach (var directory in new[] { "core", "interop", Path.Combine("plugins", "sptushonka") })
            {
                var path = Path.Combine(bep, directory, name.Name + ".dll");
                if (File.Exists(path))
                    return LoadFromAssemblyPath(path);
            }
            return null;
        }
    }

    [Test]
    public void AllHooksBindToNativeMethodsInTheInstalledClient()
    {
        var bep = Path.Combine(Environment.GetEnvironmentVariable("HIDELOCKEDFLEA_TEST_SPT_PATH")!, "BepInEx");
        var context = new ClientContext(bep);
        try
        {
            var plugin = context.LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, "Liquidwarp-HideLockedFlea.Client.dll"));
            var interop = context.LoadFromAssemblyName(new AssemblyName("Il2CppInterop.Common"));
            var nativeField = interop.GetType("Il2CppInterop.Common.Il2CppInteropUtils", true)!
                .GetMethod("GetIl2CppMethodInfoPointerFieldForGeneratedMethod")!;
            var patches = plugin.GetTypes().Where(t => t.BaseType?.FullName == "SPTushonka.Reflection.Patching.ModulePatch").ToArray();
            var targets = new List<string>();
            foreach (var patch in patches)
            {
                var resolve = patch.GetMethod("GetTargetMethod", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var target = (MethodInfo)resolve.Invoke(RuntimeHelpers.GetUninitializedObject(patch), null)!;
                Assert.That(nativeField.Invoke(null, [target]), Is.Not.Null, patch.Name);
                targets.Add($"{target.DeclaringType!.Name}.{target.Name}({string.Join(", ", target.GetParameters().Select(p => p.ParameterType.Name))})");
                foreach (var hook in patch.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                             .Where(m => m.Name is "Prefix" or "Postfix" or "Finalizer"))
                {
                    Assert.That(hook.CustomAttributes.Select(a => a.AttributeType.Name), Does.Contain($"Patch{hook.Name}Attribute"));
                    foreach (var parameter in hook.GetParameters())
                    {
                        var expected = parameter.Name switch
                        {
                            "__instance" => target.DeclaringType,
                            "__result" => target.ReturnType,
                            "__state" => hook.Name == "Prefix" ? typeof(bool).MakeByRefType() : typeof(bool),
                            _ => target.GetParameters().SingleOrDefault(p => p.Name == parameter.Name)?.ParameterType
                        };
                        Assert.That(parameter.ParameterType, Is.EqualTo(expected), $"{patch.Name}.{hook.Name}({parameter.Name})");
                    }
                }
            }

            Assert.That(targets, Is.EquivalentTo(new[]
            {
                "RagFair.GetOffers(Boolean, FilterRule)", "BackendRequestParams.CreateFromLegacyParams(SendRequest)",
                "RagFair.SaveRuleAsDefault()", "RagfairScreen.Close()", "RagfairFilterWindow.Awake()", "RagfairFilterWindow.Show(RagFair)",
                "OfferViewList.ManageOffers(OffersWithNodes)"
            }));
        }
        finally
        {
            context.Unload();
        }
    }
}
