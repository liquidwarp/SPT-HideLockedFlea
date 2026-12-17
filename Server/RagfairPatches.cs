using System;
using System.Collections.Concurrent;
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

internal sealed class OfferLocks(Dictionary<MongoId, TraderAssort> traderAssorts, PmcData? pmcProfile, RagfairLevelService? levels)
{
    private readonly Dictionary<MongoId, HashSet<MongoId>> _assortIds =
        traderAssorts.ToDictionary(pair => pair.Key, pair => pair.Value.Items.Select(item => item.Id).ToHashSet());

    public bool IsLocked(RagfairOffer offer) => IsExcluded(offer, null);

    public bool IsExcluded(RagfairOffer offer, OfferOwnerType? owner)
    {
        if (!offer.IsTraderOffer())
            return owner == OfferOwnerType.TraderOwnerType || PlayerOfferLocked(offer, pmcProfile, levels);
        if (owner == OfferOwnerType.PlayerOwnerType)
            return true;

        var seller = offer.User.Id;
        return !_assortIds.TryGetValue(seller, out var ids) || !ids.Contains(offer.Root)
            || TraderUnavailable(offer, pmcProfile) || HasQuestLockedItem(offer, traderAssorts[seller]);
    }

    // A numeric lookup can outlive the search. Recheck just this seller against the current profile.
    public static bool IsLockedOnLookup(MongoId sessionId, RagfairOffer offer, PmcData? profile,
        TradersTable traders, RagfairConfig flea, TraderAssortHelper assorts, RagfairLevelService levels)
    {
        if (!offer.IsTraderOffer())
            return PlayerOfferLocked(offer, profile, levels);

        var seller = offer.User.Id;
        if (!traders.ContainsKey(seller) || !flea.Traders.ContainsKey(seller) || TraderUnavailable(offer, profile))
            return true;

        var assort = assorts.GetAssort(sessionId, seller, showLockedAssorts: true);
        return !assort.Items.Exists(item => item.Id == offer.Root) || HasQuestLockedItem(offer, assort);
    }

    // On BE 64eb88e even search results can lack a lock flag for level-restricted offers.
    private static bool PlayerOfferLocked(RagfairOffer offer, PmcData? profile, RagfairLevelService? levels) =>
        offer.Locked == true || (levels != null && offer.Items is { } items && levels.IsLocked(items, profile?.Info?.Level ?? 0, out _));

    private static bool TraderUnavailable(RagfairOffer offer, PmcData? profile) =>
        profile?.TradersInfo?.TryGetValue(offer.User.Id, out var trader) == true
        && (trader.Unlocked == false || trader.Disabled == true || trader.LoyaltyLevel < offer.LoyaltyLevel);

    private static bool HasQuestLockedItem(RagfairOffer offer, TraderAssort assort)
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
    private static RagfairOfferService _offers = null!;

    public GetOfferByInternalIdPatch(TradersTable traders, RagfairConfig flea, TraderAssortHelper assorts, ProfileHelper profiles,
        RagfairLevelService levels, RagfairOfferService offers)
    {
        _offers = offers;
        _isLocked = (sessionId, offer) => OfferLocks.IsLockedOnLookup(sessionId, offer,
            profiles.GetPmcProfile(sessionId), traders, flea, assorts, levels);
    }

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(RagfairController), nameof(RagfairController.GetOfferByInternalId));

    [PatchPostfix]
    public static void Postfix(MongoId sessionId, GetRagfairOfferByIdRequest request, ref RagfairOffer? __result)
    {
        if (!ProfileSettings.HideLocked(sessionId))
            return;

        // The first offer with this number may be left over from a different search.
        if (request.Id is int number && GetOffersPatch.TryGetVisibleId(sessionId, number, out var id))
        {
            __result = _offers.GetOfferByOfferId(id);
            if (__result != null && __result.InternalId != number)
                __result = __result with { InternalId = number };
        }

        if (__result is { } offer && _isLocked(sessionId, offer))
            __result = null;
    }
}

[Injectable]
public class GetOffersPatch : AbstractPatch
{
    private static readonly ConcurrentDictionary<MongoId, Dictionary<int, MongoId>> LastPages = new();

    internal static bool TryGetVisibleId(MongoId sessionId, int number, out MongoId id)
    {
        id = default;
        return LastPages.TryGetValue(sessionId, out var page) && page.TryGetValue(number, out id);
    }

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(RagfairController), nameof(RagfairController.GetOffers));

    [PatchPrefix]
    internal static void Prefix(MongoId sessionID, out CurrentSearch __state)
    {
        __state = CurrentSearch.Active;
        CurrentSearch.Active = new() { HideLocked = ProfileSettings.HideLocked(sessionID) };
    }

    [PatchPostfix]
    internal static void Postfix(MongoId sessionID, GetOffersResult __result)
    {
        if (!CurrentSearch.Active.HideLocked || __result?.Offers is not { Count: > 0 } offers)
        {
            LastPages.TryRemove(sessionID, out _);
            return;
        }

        // Save only the returned page. Another search can renumber the shared market objects.
        var page = new Dictionary<int, MongoId>(offers.Count);
        foreach (var offer in offers)
            if (offer.InternalId is int number)
                page[number] = offer.Id;
        LastPages[sessionID] = page;
    }

    [PatchFinalizer]
    internal static void Finalizer(CurrentSearch __state) => CurrentSearch.Active = __state;
}

[Injectable]
public class GetOffersForSearchTypePatch : AbstractPatch
{
    private static RagfairLevelService _levels = null!;

    public GetOffersForSearchTypePatch(RagfairLevelService levels) => _levels = levels;

    // The method is protected, have to refer to it by string name.
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(RagfairController), "GetOffersForSearchType");

    [PatchPostfix]
    public static void Postfix(Dictionary<MongoId, TraderAssort> traderAssorts, PmcData pmcProfile)
    {
        if (CurrentSearch.Active.HideLocked)
            CurrentSearch.Active.OfferLocks = new OfferLocks(traderAssorts, pmcProfile, _levels);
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
            results.RemoveAll(locks.IsLocked);
    }
}

[Injectable]
public class GetCategoriesFromOffersPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(RagfairCategoriesService), nameof(RagfairCategoriesService.GetCategoriesFromOffers));

    [PatchPrefix]
    public static void Prefix(ref IEnumerable<RagfairOffer> offers, SearchRequestData searchRequestData)
    {
        if (CurrentSearch.Active.OfferLocks is { } locks)
            offers = offers.Where(offer => !locks.IsExcluded(offer, searchRequestData.OfferOwnerType));
    }
}
