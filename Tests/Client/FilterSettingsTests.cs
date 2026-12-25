using EFT.UI.Ragfair;
using Liquidwarp.HideLockedFlea.Server.Tests;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;
using SPTarkov.Server.Core.Models.Enums;

namespace Liquidwarp.HideLockedFlea.Client.Tests;

[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
[NonParallelizable]
public class FilterSettingsTests
{
    private sealed class TestServices : FleaFilterServices
    {
        public readonly Dictionary<string, int> Preferences = [];
        public override int ReadPreference(string key, int fallback) => Preferences.GetValueOrDefault(key, fallback);
        public override void SavePreference(string key, int value) => Preferences[key] = value;
    }

    private readonly TestServices _services = new();
    private FleaFilterServices _original = null!;

    [SetUp]
    public void SetUp()
    {
        _original = FleaFilterServices.Current;
        FleaFilterServices.Current = _services;
        RagfairScreenClosePatch.Postfix();
    }

    [TearDown]
    public void TearDown()
    {
        RagfairScreenClosePatch.Postfix();
        FleaFilterServices.Current = _original;
    }

    [Test]
    public void ApplyAndResetFollowOnlyTheirOwnWindowAcrossReopens()
    {
        var all = new Window(EViewListType.AllOffers);
        var wish = new Window(EViewListType.WishList);
        var first = all.Bind();
        var second = wish.Bind();
        all.Checked = true;
        first.Apply();
        first.Apply();
        Assert.That(all.Refreshes, Is.EqualTo(1));
        Assert.That(wish.Refreshes, Is.Zero);
        Assert.That(HideLockedSetting.Get(EViewListType.AllOffers), Is.True);
        Assert.That(HideLockedSetting.Get(EViewListType.WishList), Is.False);

        wish.Checked = true;
        second.Apply();
        first.Reset();
        Assert.That(HideLockedSetting.Get(EViewListType.AllOffers), Is.False);
        Assert.That(HideLockedSetting.Get(EViewListType.WishList), Is.True);
        Assert.That(wish.Refreshes, Is.EqualTo(1));

        // EFT can show the same window for another view without running Awake again.
        all.View = EViewListType.WishList;
        first.Reset();
        Assert.That(HideLockedSetting.Get(EViewListType.WishList), Is.False);
        Assert.That(all.Refreshes, Is.EqualTo(3));
        first.Apply();
        Assert.That(HideLockedSetting.Get(EViewListType.WishList), Is.True);
        Assert.That(HideLockedSetting.Get(EViewListType.AllOffers), Is.False);
        Assert.That(all.Refreshes, Is.EqualTo(4));
        wish.Closed = true;
        second.Reset();
        Assert.That(HideLockedSetting.Get(EViewListType.WishList), Is.True);
        Assert.That(wish.Refreshes, Is.EqualTo(1));
    }

    private sealed class Window(EViewListType view)
    {
        internal EViewListType View = view;
        internal bool Checked, Closed;
        internal int Refreshes;

        internal (Action Apply, Action Reset) Bind() => FilterWindowAwakePatch.Listeners(
            () => Closed ? null : this, w => w.View, () => Checked, w => w.Refreshes++);
    }

    [Test]
    public void ApplyingOnlyRefreshesOnChangesAndPreservesTheOtherView()
    {
        Assert.That(HideLockedSetting.Set(EViewListType.AllOffers, false), Is.False);
        Assert.That(HideLockedSetting.Set(EViewListType.AllOffers, true), Is.True);
        Assert.That(HideLockedSetting.Set(EViewListType.AllOffers, true), Is.False);
        Assert.That(HideLockedSetting.Get(EViewListType.WishList), Is.False);
        Assert.That(_services.Preferences, Is.Empty);
    }

    [Test]
    public void RememberSelectedReadsExistingKeysAndSavesOnlyTheChosenView()
    {
        const string allKey = "Liquidwarp.HideLockedFlea.DefaultFilterRule_AllOffers";
        const string wishKey = "Liquidwarp.HideLockedFlea.DefaultFilterRule_WishList";
        _services.Preferences[allKey] = 1;
        Assert.That(HideLockedSetting.Get(EViewListType.AllOffers), Is.True);

        HideLockedSetting.Set(EViewListType.AllOffers, false);
        HideLockedSetting.Set(EViewListType.WishList, true);
        HideLockedSetting.SaveAsDefault(EViewListType.WishList);
        Assert.That(_services.Preferences[allKey], Is.EqualTo(1));
        Assert.That(_services.Preferences[wishKey], Is.EqualTo(1));

        RagfairScreenClosePatch.Postfix();
        Assert.That(HideLockedSetting.Get(EViewListType.AllOffers), Is.True);
        Assert.That(HideLockedSetting.Get(EViewListType.WishList), Is.True);
        HideLockedSetting.Set(EViewListType.WishList, false);
        HideLockedSetting.SaveAsDefault(EViewListType.WishList);
        RagfairScreenClosePatch.Postfix();
        Assert.That(HideLockedSetting.Get(EViewListType.WishList), Is.False);
    }

    [TestCase(EViewListType.AllOffers, true)]
    [TestCase(EViewListType.WishList, true)]
    [TestCase(EViewListType.MyOffers, false)]
    [TestCase(EViewListType.WeaponBuild, false)]
    [TestCase(EViewListType.Handbook, false)]
    [TestCase(EViewListType.RequirementsWindow, false)]
    public void ResetOnlyChangesTheViewsEftResets(EViewListType view, bool resets)
    {
        HideLockedSetting.Set(view, true);
        Assert.That(HideLockedSetting.Reset(view), Is.EqualTo(resets));
        Assert.That(HideLockedSetting.Get(view), Is.EqualTo(!resets));
        Assert.That(HideLockedSetting.Reset(view), Is.False);
    }

    [TestCase(false, true)]
    [TestCase(true, false)]
    public void ExactIdUsesAllOffersEvenDuringAWishlistSearch(bool all, bool wish)
    {
        HideLockedSetting.Set(EViewListType.AllOffers, all);
        HideLockedSetting.Set(EViewListType.WishList, wish);
        var lookup = "/client/ragfair/offer/findbyid";
        var expected = lookup + (all ? "?hideLockedFlea=1" : "?hideLockedFlea=0");
        Assert.That(FleaRequestPatch.FilteredPath(lookup), Is.EqualTo(expected));
        GetOffersPatch.Enter(EViewListType.WishList, out var previous);
        try
        {
            Assert.That(FleaRequestPatch.FilteredPath(lookup), Is.EqualTo(expected));
            Assert.That(FleaRequestPatch.FilteredPath("/client/ragfair/find"),
                Is.EqualTo("/client/ragfair/find?hideLockedFlea=" + (wish ? "1" : "0")));
            Assert.That(FleaRequestPatch.FilteredPath("/client/ragfair/itemMarketPrice"), Is.Null);
        }
        finally
        {
            GetOffersPatch.Finalizer(previous);
        }
    }

    [Test]
    public void NestedSearchRestoresTheOuterViewsSetting()
    {
        HideLockedSetting.Set(EViewListType.WishList, true);
        GetOffersPatch.Enter(EViewListType.WishList, out var previous);
        try
        {
            GetOffersPatch.Enter(EViewListType.AllOffers, out var outer);
            try
            {
                Assert.That(GetOffersPatch.HideLocked, Is.False);
            }
            finally
            {
                GetOffersPatch.Finalizer(outer);
            }
            Assert.That(GetOffersPatch.HideLocked, Is.True);
        }
        finally
        {
            GetOffersPatch.Finalizer(previous);
        }
        Assert.That(GetOffersPatch.HideLocked, Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void EachSearchCarriesTheCheckboxThroughAFreshServerAndAnEftRetry(bool hideLocked)
    {
        HideLockedSetting.Set(EViewListType.AllOffers, hideLocked);
        GetOffersPatch.Enter(EViewListType.AllOffers, out var previous);
        string path;
        try
        {
            path = FleaRequestPatch.FilteredPath("/client/ragfair/find")
                ?? throw new AssertionException("The search request did not receive a filter path.");
        }
        finally
        {
            GetOffersPatch.Finalizer(previous);
        }

        foreach (var suffix in new[] { "", "?retry=1" })
        {
            var uri = new Uri("https://eft.test" + path + suffix);
            var context = new DefaultHttpContext();
            context.Request.Path = uri.AbsolutePath;
            context.Request.QueryString = QueryString.FromUriComponent(uri);
            var accessor = new HttpContextAccessor { HttpContext = context };
            try
            {
                var market = new FleaMarket();
                var locked = market.Offer(loyalty: 4);
                var player = market.Offer(OfferCreator.Player);
                Assert.That(market.Search(market.Session, locked, player),
                    Is.EqualTo(hideLocked ? new[] { player } : new[] { locked, player }));
            }
            finally
            {
                accessor.HttpContext = null;
            }
        }
    }
}
