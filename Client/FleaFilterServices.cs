using EFT;
using EFT.UI;
using UnityEngine;

namespace Liquidwarp.HideLockedFlea.Client;

internal class FleaFilterServices
{
    internal static FleaFilterServices Current { get; set; } = new();

    public virtual int ReadPreference(string key, int fallback) => PrefsUtils.GetInt(key, fallback);

    public virtual void SavePreference(string key, int value) => PrefsUtils.SetInt(key, value);

    public static UpdatableToggle DuplicateToggle(UpdatableToggle original, string name, string label)
    {
        var copy = Object.Instantiate(original, original.transform.parent, false);
        copy.name = name;
        copy.transform.SetSiblingIndex(original.transform.GetSiblingIndex() + 1);

        var text = copy.GetComponentInChildren<LocalizedText>(true);
        if (text != null)
            text.LocalizationKey = label;
        return copy;
    }
}
