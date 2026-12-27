using NUnit.Framework;
using Status = EFT.UI.Ragfair.RagFair.ERagFairStatus;

namespace Liquidwarp.HideLockedFlea.Client.Tests;

[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class UnlockBannerTests
{
    private const string Warning = "warning";
    private readonly List<string> _rows = [Warning, "first", "second"];
    private readonly UnlockBanner<string> _banner;

    public UnlockBannerTests() =>
        _banner = new(Warning, _rows.Remove, _rows.Contains, _rows.Insert);

    [Test]
    public void TogglingOnAndOffPreservesOfferOrderAndRestoresOnce()
    {
        _banner.Refresh(false, Status.LevelCapped, 2);
        Assert.That(_rows, Is.EqualTo(new[] { Warning, "first", "second" }));

        _banner.Refresh(true, Status.LevelCapped, 2);
        Assert.That(_rows, Is.EqualTo(new[] { "first", "second" }));

        _banner.Refresh(false, Status.LevelCapped, 2);
        Assert.That(_rows, Is.EqualTo(new[] { Warning, "first", "second" }));

        _rows.Remove(Warning);
        _banner.Refresh(false, Status.LevelCapped, 2);
        Assert.That(_rows, Is.EqualTo(new[] { "first", "second" }));
    }

    [Test]
    public void RefreshHidesReinsertedWarningAndRemembersAnEarlierRemoval()
    {
        _banner.Refresh(true, Status.LevelCapped, 2);
        _rows.Insert(0, Warning);
        _banner.Refresh(true, Status.LevelCapped, 2);
        Assert.That(_rows, Is.EqualTo(new[] { "first", "second" }));

        _banner.Refresh(true, Status.LevelCapped, 2);
        _banner.Refresh(false, Status.LevelCapped, 2);
        Assert.That(_rows, Is.EqualTo(new[] { Warning, "first", "second" }));
    }

    [Test]
    public void TurningOffDoesNotDuplicateAWarningAlreadyRestoredByEft()
    {
        _banner.Refresh(true, Status.LevelCapped, 2);
        _rows.Insert(0, Warning);
        _banner.Refresh(false, Status.LevelCapped, 2);
        Assert.That(_rows, Is.EqualTo(new[] { Warning, "first", "second" }));
    }

    [Test]
    public void TurningOffDoesNotCreateAWarningTheModNeverRemoved()
    {
        _rows.Remove(Warning);
        _banner.Refresh(true, Status.LevelCapped, 2);
        _banner.Refresh(false, Status.LevelCapped, 2);
        Assert.That(_rows, Is.EqualTo(new[] { "first", "second" }));
    }

    [TestCase(Status.Banned)]
    [TestCase(Status.Disabled)]
    public void OtherWarningsStayVisibleWhenEftReusesTheRow(Status status)
    {
        _banner.Refresh(true, Status.LevelCapped, 2);
        _rows.Insert(0, Warning);
        _banner.Refresh(true, status, 2);
        Assert.That(_rows, Is.EqualTo(new[] { Warning, "first", "second" }));
    }

    [TestCase(Status.Available, 2)]
    [TestCase(Status.LevelCapped, 0)]
    public void UnlockingOrClearingResultsCancelsPendingRestoration(Status status, int count)
    {
        _banner.Refresh(true, Status.LevelCapped, 2);
        if (count == 0) _rows.Clear();
        _banner.Refresh(true, status, count);

        _rows.Add("new offer");
        _banner.Refresh(false, Status.LevelCapped, _rows.Count);
        Assert.That(_rows, Does.Not.Contain(Warning));
    }
}
