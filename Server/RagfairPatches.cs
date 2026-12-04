using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Helpers.Traders;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Ragfair;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.Ragfair;

namespace Liquidwarp.HideLockedFlea.Server;

internal struct CurrentSearch
{
    [ThreadStatic] public static CurrentSearch Active;
    public bool HideLocked;
    public OfferLocks? OfferLocks;
}

internal sealed class OfferLocks(Dictionary<MongoId, TraderAssort> traderAssorts, PmcData? pmcProfile)
{
    private readonly Dictionary<MongoId, HashSet<MongoId>> _assortIds =
        traderAssorts.ToDictionary(pair => pair.Key, pair => pair.Value.Items.Select(item => item.Id).ToHashSet());

    public bool IsLocked(RagfairOffer offer, RagfairLevelService? levels = null)
    {
        if (!offer.IsTraderOffer())
            return PlayerOfferLocked(offer, pmcProfile, levels);
        var seller = offer.User.Id;
        return !_assortIds.TryGetValue(seller, out var ids) || !ids.Contains(offer.Root)
            || TraderUnavailable(offer, pmcProfile) || HasQuestLockedItem(offer, traderAssorts[seller]);
    }

    // SPT marks search-result copies. Category counts and ID lookups can see the original offer.
    internal static bool PlayerOfferLocked(RagfairOffer offer, PmcData? profile, RagfairLevelService? levels) =>
        offer.Locked == true || (levels != null && offer.Items is { } items && levels.IsLocked(items, profile?.Info?.Level ?? 0, out _));

    internal static bool TraderUnavailable(RagfairOffer offer, PmcData? profile) =>
        profile?.TradersInfo?.TryGetValue(offer.User.Id, out var trader) == true
        && (trader.Unlocked == false || trader.Disabled == true || trader.LoyaltyLevel < offer.LoyaltyLevel);

    internal static bool HasQuestLockedItem(RagfairOffer offer, TraderAssort assort)
    {
        bool IsFlagged(MongoId id) => assort.BarterScheme.TryGetValue(id, out var alternatives)
            && alternatives.Any(barters => barters.Any(barter => barter.SptQuestLocked == true));

        if (IsFlagged(offer.Root))
            return true;
        if (offer.Items is { } items)
        {
            foreach (var item in items)
            {
                if (item.Id != offer.Root && IsFlagged(item.Id))
                    return true;
            }
        }
        return false;
    }
}

[Injectable]
public class GetOfferByInternalIdPatch : AbstractPatch
{
    private static Func<MongoId, RagfairOffer, bool> _isLocked = null!;

    public GetOfferByInternalIdPatch(TradersTable traders, RagfairConfig flea, TraderAssortHelper assorts, ProfileHelper profiles, RagfairLevelService levels)
    {
        _isLocked = (sessionId, offer) =>
        {
            var profile = profiles.GetPmcProfile(sessionId);
            if (!offer.IsTraderOffer())
                return OfferLocks.PlayerOfferLocked(offer, profile, levels);

            var seller = offer.User.Id;
            if (!traders.ContainsKey(seller) || !flea.Traders.ContainsKey(seller)
                || OfferLocks.TraderUnavailable(offer, profile))
                return true;

            var assort = assorts.GetAssort(sessionId, seller, showLockedAssorts: true);
            return !assort.Items.Exists(item => item.Id == offer.Root) || OfferLocks.HasQuestLockedItem(offer, assort);
        };
    }

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(RagfairController), nameof(RagfairController.GetOfferByInternalId));

    [PatchPostfix]
    public static void Postfix(MongoId sessionId, ref RagfairOffer? __result)
    {
        if (__result is { } offer && ProfileSettings.HideLocked(sessionId) && _isLocked(sessionId, offer))
            __result = null;
    }
}

[Injectable]
public class GetOffersPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(RagfairController), nameof(RagfairController.GetOffers));

    [PatchPrefix]
    internal static void Prefix(MongoId sessionID, out CurrentSearch __state)
    {
        __state = CurrentSearch.Active;
        CurrentSearch.Active = new() { HideLocked = ProfileSettings.HideLocked(sessionID) };
    }

    [PatchFinalizer]
    internal static void Finalizer(CurrentSearch __state) => CurrentSearch.Active = __state;
}

[Injectable]
public class GetOffersForSearchTypePatch : AbstractPatch
{
    // The method is protected, have to refer to it by string name.
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(RagfairController), "GetOffersForSearchType");

    [PatchPostfix]
    public static void Postfix(Dictionary<MongoId, TraderAssort> traderAssorts, PmcData pmcProfile)
    {
        if (CurrentSearch.Active.HideLocked)
            CurrentSearch.Active.OfferLocks = new OfferLocks(traderAssorts, pmcProfile);
    }
}

[Injectable]
public class AddIndexValueToOffersPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(RagfairController), "AddIndexValueToOffers");

    [PatchPostfix]
    public static void Postfix(IEnumerable<RagfairOffer> offers)
    {
        // GetOffers passes its results list here. Keep SPT's numeric IDs, then filter before sorting and paging.
        if (CurrentSearch.Active.OfferLocks is { } locks && offers is List<RagfairOffer> results)
            results.RemoveAll(offer => locks.IsLocked(offer));
    }
}

[Injectable]
public class GetCategoriesFromOffersPatch : AbstractPatch
{
    private static RagfairLevelService _levels = null!;

    public GetCategoriesFromOffersPatch(RagfairLevelService levels) => _levels = levels;

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(RagfairCategoriesService), nameof(RagfairCategoriesService.GetCategoriesFromOffers));

    [PatchPrefix]
    public static void Prefix(ref IEnumerable<RagfairOffer> offers)
    {
        if (CurrentSearch.Active.OfferLocks is { } locks)
            offers = offers.Where(offer => !locks.IsLocked(offer, _levels));
    }
}
