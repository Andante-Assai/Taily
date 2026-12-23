// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using Microsoft.Win32;

internal static class BlinkPreference
{
    private static readonly string Backup =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Taily",
                     "blink-before.txt");

    public static bool IsSteady
    {
        get {
            return Win.GetCaretBlinkTime() == uint.MaxValue;
        }
    }

    // Only the tray command changes this per-user Windows preference. Do not
    // overwrite a new preference at login or when an app gains keyboard focus.
    public static void SetSteady(bool steady)
    {
        uint previous = Win.GetCaretBlinkTime();
        if (steady == (previous == uint.MaxValue))
            return;
        if (previous == 0)
            throw new Win32Exception();

        uint interval;
        if (steady)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Backup));
            File.WriteAllText(Backup, previous.ToString(CultureInfo.InvariantCulture));
            interval = uint.MaxValue;
        }
        else if (!File.Exists(Backup) || !uint.TryParse(File.ReadAllText(Backup), out interval) ||
                 interval == 0 || interval == uint.MaxValue)
        {
            interval = 530;
        }

        using (var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", true))
        {
            if (key == null)
                throw new InvalidOperationException("无法打开当前用户的桌面设置。");
            if (!Win.SetBlink(interval))
                throw new Win32Exception();
            try
            {
                string value = steady ? "-1" : interval.ToString(CultureInfo.InvariantCulture);
                key.SetValue("CursorBlinkRate", value, RegistryValueKind.String);
            }
            catch
            {
                Win.SetBlink(previous);
                throw;
            }
        }
    }
}
