# Harmony patch inventory

Hide Locked Flea patches **7 client and 5 server targets** on SPT 5.0. Native call sites were checked on EFT 48982. [Client registration](../Client/Plugin.cs) · [Server registration](../Server/Mod.cs)

## Client filter window and preferences

Each flea view defaults to off until a preference is saved. **Remember selected** writes that view’s choice to its existing `Liquidwarp.HideLockedFlea.DefaultFilterRule_<view>` PlayerPrefs key. Closing the flea discards temporary choices. [Client patches](../Client/RagfairPatches.cs) · [Toggle and preference access](../Client/FleaFilterServices.cs)

| Patch | Target | Hook | Feature |
| --- | --- | --- | --- |
| `FilterWindowAwakePatch` | `RagfairFilterWindow.Awake()` | Prefix | Clones the “Only functional” toggle and registers this window’s Apply and Reset listeners before EFT registers its own. Apply requests a refresh when the choice changes. Reset clears it for All Offers and Wish List. |
| `FilterWindowShowPatch` | `RagfairFilterWindow.Show(RagFair)` | Postfix | Displays the active view’s choice on the window that opened, without firing a change event. |
| `SaveRuleAsDefaultPatch` | `RagFair.SaveRuleAsDefault()` | Postfix | Saves the checkbox with EFT’s other defaults when Apply or Reset saves the rule. |
| `RagfairScreenClosePatch` | `RagfairScreen.Close()` | Postfix | Clears the current choices so the next visit reads the saved defaults. |

On build 48982, `RagfairScreen.ToggleFilterWindow` inlines the two-argument positioning overload and calls `Show(RagFair)` at RVA `0x195F903`. Apply and Reset call `SaveRuleAsDefault` at `0x193A8AE` and `0x193AA74`. The screen’s `Close` override clears the saved-rule dictionary inline, so patching `RagFair.ClearSavedFilters` would miss screen closure. The client tests check the three direct calls in the installed native binary as well as the wrapper bindings. [Binding and native call tests](../Tests/Client/PatchBindingTests.cs)

## Client unlock level banner

The [F12 setting](../Client/Plugin.cs) hides the unlock level banner by default. EFT uses the same warning row for a level lock, a ban and a disabled market. The [banner patch](../Client/RagfairPatches.cs) checks `RagFair.ERagFairStatus.LevelCapped` so it works across languages and server unlock levels.

| Patch | Target | Hook | Feature |
| --- | --- | --- | --- |
| `UnlockBannerPatch` | `OfferViewList.ManageOffers(OffersWithNodes)` | Postfix | Removes the level warning from the displayed rows after EFT updates them. Turning the setting off restores the row if it still applies. |

On build 48982, `OfferViewList.Show` calls `ManageOffers` at RVA `0x1956653`. EFT subscribes to `offers.ItemsChanged` and inserts the warning at index zero for a nonempty list when the market is unavailable. The patch subscribes after EFT and edits only the scroller’s rows. Each list tracks whether the mod removed its warning. Empty results or a change away from the level lock cancel restoration. The list’s disposable container releases both listeners on rebind or close. [Banner behavior tests](../Tests/Client/UnlockBannerTests.cs) · [Native call test](../Tests/Client/PatchBindingTests.cs)

## Client flea requests

| Patch | Target | Hook | Feature |
| --- | --- | --- | --- |
| `GetOffersPatch` | `RagFair.GetOffers(bool, FilterRule)` | Prefix + finalizer | Reads the view from the queued rule and scopes its choice to synchronous request construction. Restores the prior thread-local value when EFT returns its task or throws. |
| `FleaRequestPatch` | `BackendRequestParams.CreateFromLegacyParams(SendRequest)` | Postfix | Adds `?hideLockedFlea=1` or `0` to the outgoing flea search path. Numeric offer lookups use All Offers, the view EFT selects for that search. |

Both `RagFair.GetOffers` and `EftClientBackendSession.FindById` reach the patched factory before awaiting the response. The request flag wins even on retries (`?hideLockedFlea=1?retry=N`). Without it, the server uses the profile’s last `/hidelockedflea/settings` value or defaults to off. [Client settings tests](../Tests/Client/FilterSettingsTests.cs) · [Server request settings](../Server/SettingsRouter.cs)

## Server search results, counts, and numeric lookup

The offer root must appear in the seller’s assort. The filter checks trader availability and loyalty when the PMC has a standing record for that seller. A quest lock on any barter alternative for the root or a child item hides the entire offer. Exhausted stock and purchase limits do not hide an otherwise unlocked offer. [Offer filtering tests](../Tests/Server/OfferFilteringTests.cs)

SPT can return a level-restricted player offer with no `Locked` flag. Search results, category counts and numeric lookups all honor an explicit lock and otherwise call `RagfairLevelService.IsLocked` with the offer’s items and the requesting PMC’s level. The service checks the flea minimum even with tiers disabled. With tiers enabled it also checks item and handbook category requirements. [Server patches](../Server/RagfairPatches.cs) · [SPT level checks](https://github.com/SP-Tushonka/server-csharp/blob/64eb88e/Libraries/SPTushonka.Server.Core/Services/Ragfair/RagfairLevelService.cs)

| Patch | Target | Hook | Feature |
| --- | --- | --- | --- |
| `GetOffersPatch` | `RagfairController.GetOffers` | Prefix + postfix + finalizer | Opens the request’s filter scope, records the returned page’s offer numbers for this session, and restores any outer search on return or exception. |
| `GetOffersForSearchTypePatch` | `RagfairController.GetOffersForSearchType` | Postfix | Builds a per-trader index from SPT’s displayable assorts and the requesting PMC when filtering is enabled. |
| `AddIndexValueToOffersPatch` | `RagfairController.AddIndexValueToOffers` | Postfix | Removes locked trader and player offers after SPT assigns numeric IDs and before sorting, counting, and paging. A visible row keeps its lookup ID. |
| `GetCategoriesFromOffersPatch` | `RagfairCategoriesService.GetCategoriesFromOffers` | Prefix | Skips sellers excluded by the request before evaluating locks across the category pool. |
| `GetOfferByInternalIdPatch` | `RagfairController.GetOfferByInternalId` | Postfix | Resolves a displayed number against the live market and rechecks trader unlocks or the player offer’s level requirements. A missing or newly locked offer returns the stock missing-offer response. |

SPT reuses numbers across searches. An excluded trader can keep a number that a players-only search assigns to a different offer. Each session keeps a map from numbers to stable offer IDs for its last returned page. Empty and unfiltered searches clear it. With filtering on, a mapped number resolves by stable ID even if another player has since renumbered the market. The response preserves the displayed number without changing the shared offer. Unmapped numbers use SPT’s match with the same lock checks. With filtering off, numeric lookup uses SPT’s original result.

The server integration tests load the mod through SPT’s dependency injection, install its patches, and exercise the installed controller and numeric lookup route. [Server integration tests](../Tests/Server/SearchIntegrationTests.cs)
