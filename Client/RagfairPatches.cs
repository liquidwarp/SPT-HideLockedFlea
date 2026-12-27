using System;
using System.Collections.Generic;
using System.Reflection;
using EFT.UI;
using EFT.UI.Ragfair;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Liquidwarp.HideLockedFlea.Client;

internal static class HideLockedSetting
{
    private const string PlayerPrefsKeyPrefix = "Liquidwarp.HideLockedFlea.DefaultFilterRule_";

    public const bool DefaultValue = false;

    private static readonly Dictionary<EViewListType, bool> CurrentValues = [];

    public static bool Get(EViewListType view) => CurrentValues.TryGetValue(view, out var value) ? value : GetDefault(view);

    public static bool Set(EViewListType view, bool value)
    {
        var changed = Get(view) != value;
        CurrentValues[view] = value;
        return changed;
    }

    public static void SaveAsDefault(EViewListType view) => FleaFilterServices.Current.SavePreference(Key(view), Get(view) ? 1 : 0);

    public static bool Reset(EViewListType view) => view is (EViewListType.AllOffers or EViewListType.WishList) && Set(view, DefaultValue);

    public static void ClearCurrent() => CurrentValues.Clear();

    private static bool GetDefault(EViewListType view) => FleaFilterServices.Current.ReadPreference(Key(view), DefaultValue ? 1 : 0) == 1;

    private static string Key(EViewListType view) => PlayerPrefsKeyPrefix + view;
}

public class GetOffersPatch : ModulePatch
{
    // EFT constructs the backend request before the first await in RagFair.GetOffers.
    [ThreadStatic] internal static bool HideLocked;

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(RagFair), nameof(RagFair.GetOffers), [typeof(bool), typeof(FilterRule)]);

    [PatchPrefix]
    public static void Prefix(FilterRule filterRule, out bool __state) => Enter(filterRule.ViewListType, out __state);

    internal static void Enter(EViewListType view, out bool previous)
    {
        previous = HideLocked;
        HideLocked = HideLockedSetting.Get(view);
    }

    [PatchFinalizer]
    public static void Finalizer(bool __state) => HideLocked = __state;
}

public class FleaRequestPatch : ModulePatch
{
    private const string SearchPath = "/client/ragfair/find";
    private const string LookupPath = "/client/ragfair/offer/findbyid";
    private const string FilterOn = "?hideLockedFlea=1";
    private const string FilterOff = "?hideLockedFlea=0";

    protected override MethodBase GetTargetMethod() =>
        AccessTools.DeclaredMethod(typeof(BackendRequestParams), nameof(BackendRequestParams.CreateFromLegacyParams), [typeof(SendRequest)]);

    [PatchPostfix]
    public static void Postfix(BackendRequestParams __result)
    {
        if (FilteredPath(__result.BackendMethod) is { } path)
            __result.BackendMethod = path;
    }

    internal static string? FilteredPath(string? path) => path switch
    {
        SearchPath => GetOffersPatch.HideLocked ? SearchPath + FilterOn : SearchPath + FilterOff,
        // EFT switches to All Offers before looking up a numeric ID.
        LookupPath => HideLockedSetting.Get(EViewListType.AllOffers) ? LookupPath + FilterOn : LookupPath + FilterOff,
        _ => null
    };
}

public class SaveRuleAsDefaultPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(RagFair), nameof(RagFair.SaveRuleAsDefault));

    [PatchPostfix]
    public static void Postfix(RagFair __instance) => HideLockedSetting.SaveAsDefault(__instance.FilterRule.ViewListType);
}

public class RagfairScreenClosePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.DeclaredMethod(typeof(RagfairScreen), nameof(RagfairScreen.Close), Type.EmptyTypes);

    [PatchPostfix]
    public static void Postfix() => HideLockedSetting.ClearCurrent();
}

// Each offer list owns its own warning row, reused by EFT for several market statuses.
internal sealed class UnlockBanner<T>(T warning, Func<T, bool> remove, Func<T, bool> contains, Action<int, T> insert)
{
    internal bool RemovedByMod { get; private set; }

    internal void Refresh(bool hide, RagFair.ERagFairStatus status, int offerCount)
    {
        if (status != RagFair.ERagFairStatus.LevelCapped || offerCount == 0)
        {
            RemovedByMod = false;
            return;
        }

        if (hide)
        {
            // EFT may add the row back on any refresh. A missing row doesn't undo an earlier removal.
            if (remove(warning)) RemovedByMod = true;
            return;
        }

        if (!RemovedByMod) return;
        RemovedByMod = false;
        if (!contains(warning)) insert(0, warning);
    }
}

public class UnlockBannerPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.DeclaredMethod(typeof(OfferViewList), nameof(OfferViewList.ManageOffers), [typeof(OffersWithNodes)]);

    [PatchPostfix]
    public static void Postfix(OfferViewList __instance, OffersWithNodes offers)
    {
        var setting = Plugin.HideUnlockBanner;
        var rows = __instance._offersData;
        var banner = new UnlockBanner<Data>(__instance._availabilityWarning, rows.Remove, rows.Contains, rows.Insert);
        var lifetime = __instance._disposableContainer;

        // EFT inserts the warning into the scroller's rows when the source offers change.
        // Subscribe after EFT and edit only the rows so the scroller reclaims the space.
        void Refresh()
        {
            if (!setting.Value && !banner.RemovedByMod) return;
            if (__instance == null || __instance._offersData != rows ||
                __instance._ragfair is not { } market) return;

            banner.Refresh(setting.Value, market.Status, offers.Count);
        }

        void SettingChanged(object? sender, EventArgs args) => Refresh();
        lifetime.AddDisposable(destroy: offers.ItemsChanged.Subscribe(Refresh));
        setting.SettingChanged += SettingChanged;
        lifetime.AddDisposable(destroy: () => setting.SettingChanged -= SettingChanged);
        Refresh();
    }
}

public class FilterWindowAwakePatch : ModulePatch
{
    private const string Label = "Hide locked offers";

    internal const string ToggleName = "HideLocked";

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(RagfairFilterWindow), nameof(RagfairFilterWindow.Awake));

    [PatchPrefix]
    public static void Prefix(RagfairFilterWindow __instance)
    {
        var toggle = FleaFilterServices.DuplicateToggle(__instance._onlyFunctional, ToggleName, Label);
        // The window owns both button events. Avoid keeping it alive through its listeners.
        var owner = new Il2CppSystem.WeakReference(__instance);
        var listeners = Listeners(CurrentMarket, market => market.FilterRule.ViewListType,
            () => toggle.isOn, market => market.ForceNextUpdate = true);
        __instance._applyButton.OnClick.AddListener(listeners.Apply);
        __instance._resetButton.OnClick.AddListener(listeners.Reset);

        RagFair? CurrentMarket()
        {
            var window = owner.Target?.TryCast<RagfairFilterWindow>();
            return window == null ? null : window._ragfair;
        }
    }

    internal static (Action Apply, Action Reset) Listeners<T>(Func<T?> owner,
        Func<T, EViewListType> view, Func<bool> selected, Action<T> refresh) where T : class
    {
        return (() => UpdateFilter(reset: false), () => UpdateFilter(reset: true));

        void UpdateFilter(bool reset)
        {
            var market = owner();
            if (market == null) return;
            var current = view(market);
            if (reset ? HideLockedSetting.Reset(current) : HideLockedSetting.Set(current, selected()))
                refresh(market);
        }
    }
}

public class FilterWindowShowPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.DeclaredMethod(typeof(RagfairFilterWindow), nameof(RagfairFilterWindow.Show), [typeof(RagFair)]);

    [PatchPostfix]
    public static void Postfix(RagfairFilterWindow __instance, RagFair ragfair)
    {
        var toggle = __instance._onlyFunctional.transform.parent.Find(FilterWindowAwakePatch.ToggleName).GetComponent<UpdatableToggle>();
        toggle.SetIsOnWithoutNotify(HideLockedSetting.Get(ragfair.FilterRule.ViewListType));
    }
}
