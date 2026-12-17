using NUnit.Framework;
using SPTarkov.Server.Core.Models.Eft.Ragfair;
using SPTarkov.Server.Core.Models.Enums;

namespace Liquidwarp.HideLockedFlea.Server.Tests;

[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class OfferFilteringTests
{
    private readonly FleaMarket _market = new();

    private List<RagfairOffer> Visible(params RagfairOffer[] offers)
    {
        // SearchIntegrationTests exercises SPT's level service and request scope.
        var locks = new OfferLocks(_market.Assorts, _market.Profile, levels: null);
        return offers.Where(offer => !locks.IsLocked(offer)).ToList();
    }

    [TestCase(true, false, 1, 2, false)]
    [TestCase(true, false, 2, 2, true)]
    [TestCase(true, false, 3, 2, true)]
    [TestCase(false, false, 4, 1, false)]
    [TestCase(true, true, 4, 1, false)]
    [TestCase(null, null, 2, 2, true)]
    [TestCase(true, false, null, 2, true)]
    [TestCase(true, false, 1, null, true)]
    public void TraderAccessAndLoyaltyControlVisibility(bool? unlocked, bool? disabled, int? loyalty, int? required, bool visible)
    {
        _market.TraderInfo.Unlocked = unlocked;
        _market.TraderInfo.Disabled = disabled;
        _market.TraderInfo.LoyaltyLevel = loyalty;
        var offer = _market.Offer(loyalty: required);

        Assert.That(Visible(offer).Contains(offer), Is.EqualTo(visible));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void MissingTraderStandingFallsBackToTheAssort(bool missingDictionary)
    {
        _market.Profile.TradersInfo = missingDictionary ? null : [];
        var available = _market.Offer();
        var missing = _market.Offer();
        _market.Assort.Items.RemoveAll(item => item.Id == missing.Root);

        Assert.That(Visible(missing, available), Is.EqualTo(new[] { available }));
    }

    [Test]
    public void AQuestLockOnALaterBarterAlternativeOnlyHidesThatAssortRoot()
    {
        var locked = _market.Offer();
        var unlocked = _market.Offer();
        _market.Assort.BarterScheme[locked.Root] = [[new()], [new() { SptQuestLocked = false }, new() { SptQuestLocked = true }]];
        _market.Assort.BarterScheme[unlocked.Root] = [[new(), new() { SptQuestLocked = false }]];

        Assert.That(Visible(unlocked, locked), Is.EqualTo(new[] { unlocked }));

        _market.Assort.BarterScheme[locked.Root][1][1].SptQuestLocked = false;
        Assert.That(Visible(locked), Is.EqualTo(new[] { locked }));
    }

    [Test]
    public void AQuestLockedChildHidesTheWholeBundleUntilTheQuestUnlocks()
    {
        var bundle = _market.Offer();
        var child = _market.AddQuestLockedChild(bundle);

        Assert.That(Visible(bundle), Is.Empty);
        _market.Assort.BarterScheme.Remove(child.Id);
        Assert.That(Visible(bundle), Is.EqualTo(new[] { bundle }));
    }

    [Test]
    public void OverlappingAssortIdsCannotUnlockOrQuestLockAnotherSellersOffer()
    {
        var other = new FleaMarket();
        _market.Assorts.Add(other.Trader, other.Assort);
        var offer = _market.Offer();
        other.Assort.Items.Add(offer.Items![0]);
        other.Assort.BarterScheme[offer.Root] = [[new() { SptQuestLocked = true }]];

        Assert.That(Visible(offer), Is.EqualTo(new[] { offer }));
        _market.Assort.Items.Clear();
        other.Assort.BarterScheme.Clear();
        Assert.That(Visible(offer), Is.Empty);
    }

    [Test]
    public void TwoTradersSellingTheSameItemUseTheirOwnLoyaltyLevels()
    {
        var second = new FleaMarket();
        var locked = _market.Offer(loyalty: 3);
        var available = second.Offer(loyalty: 3, template: _market.Template);
        second.TraderInfo.LoyaltyLevel = 3;
        _market.Assorts.Add(second.Trader, second.Assort);
        _market.Profile.TradersInfo!.Add(second.Trader, second.TraderInfo);

        Assert.That(Visible(locked, available), Is.EqualTo(new[] { available }));
    }

    [TestCase(OfferCreator.Player)]
    [TestCase(OfferCreator.FakePlayer)]
    public void OnlyTheMarkedPlayerOfferIsHidden(OfferCreator creator)
    {
        var trader = _market.Offer();
        var player = _market.Offer(creator);
        player.Locked = true;

        Assert.That(Visible(trader, player), Is.EqualTo(new[] { trader }));
        Assert.That(player.Locked, Is.True);
    }

    [Test]
    public void OffersWithoutCreatorMetadataUseSptsSellerClassification()
    {
        var trader = _market.Offer(loyalty: 4);
        var player = _market.Offer(OfferCreator.Player);
        trader.CreatedBy = player.CreatedBy = null;

        Assert.That(Visible(trader, player), Is.EqualTo(new[] { player }));
    }

    [Test]
    public void ExhaustedStockAndPersonalPurchaseLimitsStayVisible()
    {
        var soldOut = _market.Offer();
        soldOut.Quantity = 0;
        soldOut.Items![0].Upd!.StackObjectsCount = 0;
        var atLimit = _market.Offer();
        atLimit.BuyRestrictionCurrent = atLimit.BuyRestrictionMax = 3;

        Assert.That(Visible(soldOut, atLimit), Is.EqualTo(new[] { soldOut, atLimit }));
        Assert.That(soldOut.Items[0].Upd!.StackObjectsCount, Is.Zero);
        Assert.That(atLimit.BuyRestrictionCurrent, Is.EqualTo(3));
    }
}
