using System;
using System.Collections.Generic;
using ApoProfileSwitcher.Models;

namespace ApoProfileSwitcher.Services;

/// <summary>
/// Decides whether the current endpoint is driving headphones. Laptops expose internal speakers and
/// the headphone jack as ONE endpoint, so there is no second device to compare against: the state has
/// to be read off the endpoint itself. Three signals, cheapest first:
///   1. the friendly name (drivers rename "Speakers" to "Headphones" when a jack is inserted),
///   2. the endpoint form factor (Headphones / Headset),
///   3. the presence of a jack sub type GUID (only some drivers report it, hence opt-in).
/// </summary>
public static class JackStateEvaluator
{
    private const int FormFactorHeadphones = 3;
    private const int FormFactorHeadset = 5;

    public static JackEvaluation Evaluate(AudioDeviceInfo? device, JackDetectionSettings settings)
    {
        JackEvaluation evaluation = new JackEvaluation();
        if (device == null)
        {
            evaluation.IsHeadphones = false;
            evaluation.Reason = "no default output device";
            return evaluation;
        }

        if (!settings.Enabled)
        {
            evaluation.IsHeadphones = false;
            evaluation.Reason = "jack detection turned off";
            return evaluation;
        }

        string matchedKeyword = FindKeyword(device.FriendlyName, settings.HeadphoneNameKeywords);
        if (!string.IsNullOrEmpty(matchedKeyword))
        {
            evaluation.IsHeadphones = true;
            evaluation.Reason = "device name contains '" + matchedKeyword + "'";
            return evaluation;
        }

        if (settings.UseFormFactor && IsHeadphoneFormFactor(device.FormFactor))
        {
            evaluation.IsHeadphones = true;
            evaluation.Reason = "form factor " + AudioDeviceInfo.DescribeFormFactor(device.FormFactor);
            return evaluation;
        }

        if (settings.UseJackSubTypePresence && !string.IsNullOrEmpty(device.JackSubType))
        {
            evaluation.IsHeadphones = true;
            evaluation.Reason = "jack sub type reported";
            return evaluation;
        }

        evaluation.IsHeadphones = false;
        evaluation.Reason = "no headphone signal (form factor " + AudioDeviceInfo.DescribeFormFactor(device.FormFactor) + ")";
        return evaluation;
    }

    public static bool IsHeadphoneFormFactor(int formFactor)
    {
        return formFactor == FormFactorHeadphones || formFactor == FormFactorHeadset;
    }

    private static string FindKeyword(string friendlyName, List<string> keywords)
    {
        if (string.IsNullOrEmpty(friendlyName) || keywords == null)
        {
            return string.Empty;
        }
        foreach (string keyword in keywords)
        {
            if (string.IsNullOrWhiteSpace(keyword))
            {
                continue;
            }
            if (friendlyName.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return keyword.Trim();
            }
        }
        return string.Empty;
    }
}
