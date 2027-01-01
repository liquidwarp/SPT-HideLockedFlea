# Hide Locked Flea patches

Hide Locked Flea patches **12 runtime targets** on SPT 5.0. The [client](../Client/Plugin.cs) sends the active view’s choice with each request. The [server](../Server/Mod.cs) applies the same unlock rules to search results, category counts and numeric lookups.

## Client

The seven [client patches](../Client/RagfairPatches.cs) keep temporary choices separate from [saved preferences](../Client/FleaFilterServices.cs). Each view defaults to off.

| Target | Hook | Purpose |
| --- | --- | --- |
| `RagfairFilterWindow.Awake()` | Prefix | Clone the Only functional toggle and register Apply and Reset before EFT’s listeners. Refresh only on change. Reset covers All Offers and Wish List. |
| `RagfairFilterWindow.Show(RagFair)` | Postfix | Display the current view’s choice without firing a change event. EFT can inline the positioning overload. |
| `RagFair.SaveRuleAsDefault()` | Postfix | Save the current view’s choice with EFT’s defaults. |
| `RagfairScreen.Close()` | Postfix | Discard temporary choices here because EFT clears its rules inline. |
| `OfferViewList.ManageOffers(OffersWithNodes)` | Postfix | Subscribe after EFT to hide or restore the level warning when offers or the F12 setting change. |
| `RagFair.GetOffers(bool, FilterRule)` | Prefix and finalizer | Take the view from the queued rule. Restore the previous thread-local choice when the method returns its task or throws. |
| `BackendRequestParams.CreateFromLegacyParams(SendRequest)` | Postfix | Append `?hideLockedFlea=1` or `0` before the first await. Numeric lookups always use All Offers. |

EFT reuses one warning row for several market states. Only a nonempty `LevelCapped` list can hide the row, and only the list that removed it can restore it. Empty results or a status change cancel restoration. The list releases both listeners on rebind or close.

## Server

The [request flag](../Server/SettingsRouter.cs) takes precedence even when EFT appends `?retry=N`. Without it, the server uses the profile’s last `/hidelockedflea/settings` value or defaults to off.

| Target | Hook | Purpose |
| --- | --- | --- |
| `RagfairController.GetOffers` | Prefix, postfix and finalizer | Open the search scope, record the returned page and restore the outer scope even on failure. |
| `RagfairController.GetOffersForSearchType` | Postfix | Index the requesting PMC’s displayable assorts by seller when filtering is enabled. |
| `RagfairController.AddIndexValueToOffers` | Postfix | Remove locked offers after numbering and before sorting, counting and paging. |
| `RagfairCategoriesService.GetCategoriesFromOffers` | Prefix | Exclude sellers outside the request before checking locks across the category pool. |
| `RagfairController.GetOfferByInternalId` | Postfix | Resolve the displayed number and recheck live availability. Return the usual missing-offer result for a locked or vanished offer. |

The five [server patches](../Server/RagfairPatches.cs) share these rules when filtering is enabled.

- **Traders.** Require the root in the seller’s assort. Check access and loyalty when the PMC has a standing record. A quest lock on any barter alternative for the root or a child hides the whole offer. Stock and purchase limits do not affect visibility.
- **Players.** Honor an explicit lock. Otherwise call `RagfairLevelService.IsLocked` because a level-restricted offer can lack the flag. The flea minimum always applies, with category and item levels added for tiered flea.
- **Offer numbers.** SPT reuses numbers across searches. Each session maps its last filtered page’s numbers to stable offer IDs. Lookup preserves the displayed number on a copy if another search renumbered the offer. Unmapped numbers use SPT’s match with the same lock checks. Empty or unfiltered searches clear the map.

## Verification

Run [`./build.ps1 -Test`](../build.ps1) for [client binding and native call checks](../Tests/Client/PatchBindingTests.cs), [preferences and retries](../Tests/Client/FilterSettingsTests.cs), [banner restoration](../Tests/Client/UnlockBannerTests.cs) and [offer locks](../Tests/Server/OfferFilteringTests.cs).

## Test-only hooks

| Target | Hook and source | Purpose |
| --- | --- | --- |
| `RagfairLevelService.IsLocked` | Prefix [`InterruptLevelCheck`](../Tests/Server/SearchIntegrationTests.cs) | Detect unexpected checks for excluded sellers. |
| `RagfairSortHelper.SortOffers` | Prefix [`InterruptSort`](../Tests/Server/SearchIntegrationTests.cs) | Throw during sorting to verify that failed searches release their filters. |
