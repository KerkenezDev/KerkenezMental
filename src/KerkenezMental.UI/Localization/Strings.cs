namespace KerkenezMental.UI.Localization;

public static class Strings
{
    private static string _currentLanguage = "en";

    public static event Action? LanguageChanged;

    public static string CurrentLanguage => _currentLanguage;

    public static readonly IReadOnlyDictionary<string, string> En = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["AppTitle"] = "Kerkenez Mental",
        ["Nav.MentalHealth"] = "Mental Health",
        ["Nav.Reflections"] = "Reflections",
        ["Nav.Settings"] = "Settings",

        ["Disclaimer.Text"] = "Personal reflection space only — not medical, diagnostic, or crisis care. Raw entries never leave your PC.",
        ["Disclaimer.Dismiss"] = "Got it",
        ["FirstRun.ShortcutsPromptTitle"] = "Add Shortcuts?",
        ["FirstRun.ShortcutsPromptBody"] = "Would you like to add Kerkenez Mental shortcuts to the Start Menu (Programs\\Kerkenez) and your Desktop?",

        ["Engine.Banner.Title"] = "Local Evaluation engine not installed",
        ["Engine.Banner.Body"] = "Install the offline IQ4_XS bundle (~1.02 GB from GitHub Releases) so entries are evaluated locally. Capture still works while deferred.",
        ["Engine.Banner.Install"] = "Install (~1.02 GB)",
        ["Engine.Banner.Later"] = "Later",

        ["Mental.Prompt"] = "Write freely — let it land here and leave it behind.",
        ["Mental.Placeholder"] = "What's on your mind right now?",
        ["Mental.Submit"] = "Seal & Put Down",
        ["Mental.Hint"] = "Encrypted locally on your SSD · No past entries shown here",
        ["Mental.SealedFade"] = "Sealed safely in your vault.",
        ["Mental.QueueEmpty"] = "Vault quiet · All entries evaluated",
        ["Mental.QueueCount"] = "Encrypted locally · {0} entries queued",
        ["Mental.QueueFailed"] = "{0} failed to evaluate (Settings → Evaluation Engine)",
        ["Mental.UnlockToEval"] = "{0} entries waiting — Unlock to evaluate",
        ["Mental.UnlockBtn"] = "Unlock",
        ["Mental.Evaluating"] = "Evaluating {0}/{1} locally...",

        ["Reflect.Button"] = "Reflect",
        ["Reflect.ExportOption"] = "Export for external AI",
        ["Reflect.LastNever"] = "No reflection yet",
        ["Reflect.LastDays"] = "Last reflection: {0}d ago",
        ["Reflect.RhythmTitle"] = "30-Day Rhythm",
        ["Reflect.RhythmEmpty"] = "Calm cadence appears after a few evaluated entries.",
        ["Reflect.TakeawayTitle"] = "Latest Takeaway",
        ["Reflect.TakeawayEmpty"] = "Your most recent Reflection takeaway will rest here.",

        ["Sheet.Title"] = "Reflection",
        ["Sheet.Period"] = "Period",
        ["Sheet.PeriodSinceLast"] = "Since last reflection",
        ["Sheet.Period30d"] = "Last 30 days",
        ["Sheet.Period60d"] = "Last 60 days",
        ["Sheet.Period90d"] = "Last 90 days",
        ["Sheet.PeriodCustom"] = "Custom range",
        ["Sheet.Preview"] = "{0} evaluated · {1} pending · {2} failed",
        ["Sheet.FailedWarning"] = "{0} entries failed earlier evaluation. You can retry them or proceed without them.",
        ["Sheet.RetryFailed"] = "Retry failed",
        ["Sheet.Proceed"] = "Proceed",
        ["Sheet.Generate"] = "Run Reflection",
        ["Sheet.CopyBundle"] = "Copy to Clipboard",
        ["Sheet.SaveMd"] = "Save .md File",
        ["Sheet.ImportHeading"] = "Paste / Import Reflection Response",
        ["Sheet.ImportBtn"] = "Save to Reflections",
        ["Sheet.Close"] = "Close",
        ["Sheet.Copied"] = "Copied coded bundle (zero raw prose).",
        ["Sheet.Saved"] = "Saved to Reflections archive.",

        ["Reflections.Title"] = "Reflections Archive",
        ["Reflections.Import"] = "Paste / Import Reflection",
        ["Reflections.Locked"] = "Reflections are locked in OpSec mode. Unlock to view.",
        ["Reflections.Empty"] = "No Reflections saved yet. Run a Reflection or import one after export.",
        ["Reflections.Takeaway"] = "Pinned Takeaway",
        ["Reflections.SaveTakeaway"] = "Pin",
        ["Reflections.Export"] = "Export .md",
        ["Reflections.Delete"] = "Delete",
        ["Reflections.FollowUpTitle"] = "Ask a follow-up about this reflection",
        ["Reflections.FollowUpPlaceholder"] = "Ask about a pattern or timing shift...",
        ["Reflections.FollowUpSend"] = "Ask",
        ["Reflections.SupportFooter"] = "Personal reflection aid, not medical or diagnostic advice. If you are in distress, reach out to local professional or crisis support.",

        ["Settings.Title"] = "Settings",
        ["Settings.Security"] = "Security & Privacy",
        ["Settings.ModeStandard"] = "Standard Mode (DPAPI + Windows Hello gate)",
        ["Settings.ModeOpSec"] = "OpSec Mode (Argon2id passphrase KEK)",
        ["Settings.SwitchMode"] = "Switch Security Mode",
        ["Settings.ChangePass"] = "Change OpSec Passphrase",
        ["Settings.IdleLock"] = "Auto-lock after (minutes)",
        ["Settings.AutoShred"] = "Auto-Shred raw text after Evaluation (crypto-shredding)",
        ["Settings.LockReflections"] = "Lock saved Reflections behind OpSec gate",

        ["Settings.Sensitive"] = "Sensitive → Raw Inputs",
        ["Settings.SensitiveHint"] = "Intentionally hidden from daily view. Requires fresh verification every time you open it.",
        ["Settings.SensitiveOpen"] = "Verify & View Raw Inputs",
        ["Settings.SensitiveLock"] = "Lock Raw Inputs",
        ["Settings.SensitiveEmpty"] = "No stored raw entries (Auto-Shred may be active).",
        ["Settings.DeleteEntry"] = "Delete",

        ["Settings.Engine"] = "Evaluation Engine (IQ4_XS Only)",
        ["Settings.EngineStatus"] = "Status: {0}",
        ["Settings.EngineInstall"] = "Install / Update (~1.02 GB)",
        ["Settings.CpuOnly"] = "Force CPU-only mode (-CpuOnly)",
        ["Settings.CustomGguf"] = "Optional Custom GGUF path",
        ["Settings.BatchThreshold"] = "Auto-evaluate threshold (entries)",
        ["Settings.KeepAlive"] = "Warm keep-alive (seconds)",
        ["Settings.EvalNow"] = "Evaluate pending now",
        ["Settings.FailedSection"] = "Failed Entries",
        ["Settings.Retry"] = "Retry",
        ["Settings.Skip"] = "Delete",

        ["Settings.QuickCapture"] = "Quick Capture",
        ["Settings.DaemonStatusRunning"] = "Daemon status: Running",
        ["Settings.DaemonStatusHotkeyConflict"] = "Daemon running · Hotkey '{0}' is already in use by another app",
        ["Settings.DaemonStatusStopped"] = "Daemon status: Stopped",
        ["Settings.DaemonToggle"] = "Enable built-in native hotkey daemon (<= 2 MB RAM; turn off for 0 MB AHK mode)",
        ["Settings.DaemonStartWithWindows"] = "Start daemon automatically with Windows",
        ["Settings.DaemonShowTray"] = "Show daemon icon in system tray",
        ["Settings.DaemonApplyHotkey"] = "Apply",
        ["Settings.DaemonRestart"] = "Restart Daemon",
        ["Settings.DaemonTestOverlay"] = "Test Overlay",
        ["Settings.Hotkey"] = "Global hotkey",
        ["Settings.SubmitCtrlEnter"] = "Use Ctrl+Enter to submit (Enter adds newline)",
        ["Settings.OpenMacroDocs"] = "Open AHK v2 & macro guide",
        ["Settings.AddShortcuts"] = "Add Start Menu & Desktop shortcuts",
        ["Settings.ShortcutsCreated"] = "Shortcuts added (Start Menu\\Kerkenez & Desktop).",
        ["Settings.ShortcutsFailed"] = "Could not create one or more shortcuts.",

        ["Settings.Reflection"] = "Reflection Schedule, Language & Providers",
        ["Settings.IntervalDays"] = "Reminder interval (days)",
        ["Settings.Language"] = "Language",
        ["Settings.ShowRhythm"] = "Show 30-day Rhythm Strip",
        ["Settings.ShowTakeaway"] = "Show Latest Takeaway card",
        ["Settings.AddProvider"] = "Add OpenAI-Compatible Provider",
        ["Settings.RemoveProvider"] = "Remove",

        ["Settings.SupportTitle"] = "Need immediate support?",
        ["Settings.SupportBody"] = "Kerkenez Mental is a quiet personal journaling aid — not medical care or emergency response. In Turkey call 112 (Emergency) or ALO 183 (Social Support); elsewhere contact your local emergency line or a licensed professional."
    };

    public static readonly IReadOnlyDictionary<string, string> Tr = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["AppTitle"] = "Kerkenez Mental",
        ["Nav.MentalHealth"] = "Zihin Sağlığı",
        ["Nav.Reflections"] = "Yansımalar",
        ["Nav.Settings"] = "Ayarlar",

        ["Disclaimer.Text"] = "Yalnızca kişisel yansıma alanıdır — tıbbi, tanısal veya kriz desteği değildir. Ham girdiler bilgisayarınızdan asla çıkmaz.",
        ["Disclaimer.Dismiss"] = "Anladım",
        ["FirstRun.ShortcutsPromptTitle"] = "Kısayollar Eklensin mi?",
        ["FirstRun.ShortcutsPromptBody"] = "Kerkenez Mental kısayollarını Başlat Menüsü'ne (Programs\\Kerkenez) ve Masaüstü'ne eklemek ister misiniz?",

        ["Engine.Banner.Title"] = "Yerel Değerlendirme motoru kurulu değil",
        ["Engine.Banner.Body"] = "Girdilerin yerelde değerlendirilmesi için çevrimdışı IQ4_XS paketini (~1.02 GB, GitHub Releases) kurun. Erteleseniz de yazmaya devam edebilirsiniz.",
        ["Engine.Banner.Install"] = "Kur (~1.02 GB)",
        ["Engine.Banner.Later"] = "Sonra",

        ["Mental.Prompt"] = "Özgürce yaz — buraya bırak ve geride bırak.",
        ["Mental.Placeholder"] = "Şu an zihninde ne var?",
        ["Mental.Submit"] = "Şifrele ve Bırak",
        ["Mental.Hint"] = "SSD'nizde yerelde şifrelenir · Geçmiş girdiler burada listelenmez",
        ["Mental.SealedFade"] = "Kasanıza güvenle şifrelenip bırakıldı.",
        ["Mental.QueueEmpty"] = "Kasa sakin · Tüm girdiler değerlendirildi",
        ["Mental.QueueCount"] = "Yerelde şifreli · {0} girdi sırada",
        ["Mental.QueueFailed"] = "{0} girdi değerlendirilemedi (Ayarlar → Değerlendirme Motoru)",
        ["Mental.UnlockToEval"] = "{0} girdi bekliyor — Değerlendirmek için kilidi açın",
        ["Mental.UnlockBtn"] = "Kilidi Aç",
        ["Mental.Evaluating"] = "Yerelde değerlendiriliyor {0}/{1}...",

        ["Reflect.Button"] = "Yansıma",
        ["Reflect.ExportOption"] = "Harici yapay zekaya aktar",
        ["Reflect.LastNever"] = "Henüz yansıma yok",
        ["Reflect.LastDays"] = "Son yansıma: {0} gün önce",
        ["Reflect.RhythmTitle"] = "30 Günlük Ritim",
        ["Reflect.RhythmEmpty"] = "Birkaç değerlendirilmiş girdiden sonra sakin bir akış görünür.",
        ["Reflect.TakeawayTitle"] = "Son Çıkarım",
        ["Reflect.TakeawayEmpty"] = "En son yansıma çıkarımınız burada yer alır.",

        ["Sheet.Title"] = "Yansıma",
        ["Sheet.Period"] = "Dönem",
        ["Sheet.PeriodSinceLast"] = "Son yansımadan bu yana",
        ["Sheet.Period30d"] = "Son 30 gün",
        ["Sheet.Period60d"] = "Son 60 gün",
        ["Sheet.Period90d"] = "Son 90 gün",
        ["Sheet.PeriodCustom"] = "Özel aralık",
        ["Sheet.Preview"] = "{0} değerlendirilmiş · {1} bekleyen · {2} başarısız",
        ["Sheet.FailedWarning"] = "{0} girdi önceki değerlendirmede başarısız oldu. Tekrar deneyebilir veya atlayarak devam edebilirsiniz.",
        ["Sheet.RetryFailed"] = "Tekrar dene",
        ["Sheet.Proceed"] = "Devam et",
        ["Sheet.Generate"] = "Yansımayı Başlat",
        ["Sheet.CopyBundle"] = "Panoya Kopyala",
        ["Sheet.SaveMd"] = ".md Olarak Kaydet",
        ["Sheet.ImportHeading"] = "Yansıma Yanıtını Yapıştır / İçe Aktar",
        ["Sheet.ImportBtn"] = "Yansımalara Kaydet",
        ["Sheet.Close"] = "Kapat",
        ["Sheet.Copied"] = "Kodlanmış paket kopyalandı (ham metin yok).",
        ["Sheet.Saved"] = "Yansımalar arşivine kaydedildi.",

        ["Reflections.Title"] = "Yansımalar Arşivi",
        ["Reflections.Import"] = "Yansıma Yapıştır / İçe Aktar",
        ["Reflections.Locked"] = "Yansımalar OpSec modunda kilitli. Görüntülemek için kilidi açın.",
        ["Reflections.Empty"] = "Henüz kayıtlı yansıma yok. Bir yansıma çalıştırın veya dışa aktardıktan sonra içe aktarın.",
        ["Reflections.Takeaway"] = "Sabitlenen Çıkarım",
        ["Reflections.SaveTakeaway"] = "Sabitle",
        ["Reflections.Export"] = ".md Dışa Aktar",
        ["Reflections.Delete"] = "Sil",
        ["Reflections.FollowUpTitle"] = "Bu yansıma hakkında takip sorusu sor",
        ["Reflections.FollowUpPlaceholder"] = "Bir örüntü veya zaman değişimi hakkında sor...",
        ["Reflections.FollowUpSend"] = "Sor",
        ["Reflections.SupportFooter"] = "Kişisel yansıma aracıdır, tıbbi veya tanısal tavsiye değildir. Zorlanıyorsanız yerel profesyonel veya kriz desteğine başvurun.",

        ["Settings.Title"] = "Ayarlar",
        ["Settings.Security"] = "Güvenlik ve Gizlilik",
        ["Settings.ModeStandard"] = "Standart Mod (DPAPI + Windows Hello kapısı)",
        ["Settings.ModeOpSec"] = "OpSec Modu (Argon2id parola KEK)",
        ["Settings.SwitchMode"] = "Güvenlik Modunu Değiştir",
        ["Settings.ChangePass"] = "OpSec Parolasını Değiştir",
        ["Settings.IdleLock"] = "Otomatik kilitleme süresi (dakika)",
        ["Settings.AutoShred"] = "Değerlendirme sonrası ham metni parçala (Auto-Shred)",
        ["Settings.LockReflections"] = "Kayıtlı yansımaları OpSec kilidi arkasında tut",

        ["Settings.Sensitive"] = "Hassas → Ham Girdiler",
        ["Settings.SensitiveHint"] = "Günlük görünümden bilinçli olarak gizlidir. Her açılışta yeniden doğrulama ister.",
        ["Settings.SensitiveOpen"] = "Doğrula ve Ham Girdileri Gör",
        ["Settings.SensitiveLock"] = "Ham Girdileri Kilitle",
        ["Settings.SensitiveEmpty"] = "Saklanan ham girdi yok (Auto-Shred açık olabilir).",
        ["Settings.DeleteEntry"] = "Sil",

        ["Settings.Engine"] = "Değerlendirme Motoru (Yalnızca IQ4_XS)",
        ["Settings.EngineStatus"] = "Durum: {0}",
        ["Settings.EngineInstall"] = "Kur / Güncelle (~1.02 GB)",
        ["Settings.CpuOnly"] = "Yalnızca CPU modunu zorla (-CpuOnly)",
        ["Settings.CustomGguf"] = "İsteğe bağlı özel GGUF yolu",
        ["Settings.BatchThreshold"] = "Otomatik değerlendirme eşiği (girdi)",
        ["Settings.KeepAlive"] = "Sıcak bekleme süresi (saniye)",
        ["Settings.EvalNow"] = "Bekleyenleri şimdi değerlendir",
        ["Settings.FailedSection"] = "Başarısız Girdiler",
        ["Settings.Retry"] = "Tekrar dene",
        ["Settings.Skip"] = "Sil",

        ["Settings.QuickCapture"] = "Hızlı Yakalama",
        ["Settings.DaemonStatusRunning"] = "Servis durumu: Çalışıyor",
        ["Settings.DaemonStatusHotkeyConflict"] = "Servis çalışıyor · '{0}' kısayolu başka bir uygulama tarafından kullanılıyor",
        ["Settings.DaemonStatusStopped"] = "Servis durumu: Durduruldu",
        ["Settings.DaemonToggle"] = "Dahili yerel kısayol arka plan servisini aç (<= 2 MB RAM; 0 MB AHK modu için kapatın)",
        ["Settings.DaemonStartWithWindows"] = "Arka plan servisini Windows ile otomatik başlat",
        ["Settings.DaemonShowTray"] = "Arka plan servisi simgesini sistem tepsisinde göster",
        ["Settings.DaemonApplyHotkey"] = "Uygula",
        ["Settings.DaemonRestart"] = "Servisi Yeniden Başlat",
        ["Settings.DaemonTestOverlay"] = "Pencereyi Test Et",
        ["Settings.Hotkey"] = "Genel kısayol",
        ["Settings.SubmitCtrlEnter"] = "Göndermek için Ctrl+Enter kullan (Enter yeni satır ekler)",
        ["Settings.OpenMacroDocs"] = "AHK v2 ve makro rehberini aç",
        ["Settings.AddShortcuts"] = "Başlat Menüsü ve Masaüstü kısayollarını ekle",
        ["Settings.ShortcutsCreated"] = "Kısayollar eklendi (Başlat Menüsü\\Kerkenez ve Masaüstü).",
        ["Settings.ShortcutsFailed"] = "Bir veya daha fazla kısayol oluşturulamadı.",

        ["Settings.Reflection"] = "Yansıma Takvimi, Dil ve Sağlayıcılar",
        ["Settings.IntervalDays"] = "Hatırlatma aralığı (gün)",
        ["Settings.Language"] = "Dil",
        ["Settings.ShowRhythm"] = "30 günlük Ritim Şeridini göster",
        ["Settings.ShowTakeaway"] = "Son Çıkarım kartını göster",
        ["Settings.AddProvider"] = "OpenAI Uyumlu Sağlayıcı Ekle",
        ["Settings.RemoveProvider"] = "Kaldır",

        ["Settings.SupportTitle"] = "Acil desteğe mi ihtiyacınız var?",
        ["Settings.SupportBody"] = "Kerkenez Mental sakin bir kişisel günlük yardımcısıdır — tıbbi bakım veya acil müdahale değildir. Türkiye'de 112 (Acil) veya ALO 183 (Sosyal Destek) hatlarını arayabilir ya da bir uzmana başvurabilirsiniz."
    };

    public static void SetLanguage(string languageCode)
    {
        string normalized = string.Equals(languageCode, "tr", StringComparison.OrdinalIgnoreCase) ? "tr" : "en";
        if (_currentLanguage == normalized)
            return;

        _currentLanguage = normalized;
        LanguageChanged?.Invoke();
    }

    public static string Get(string key)
    {
        var dict = _currentLanguage == "tr" ? Tr : En;
        if (dict.TryGetValue(key, out string? value))
            return value;
        return En.TryGetValue(key, out string? fallback) ? fallback : key;
    }

    public static string Format(string key, params object[] args) =>
        string.Format(Get(key), args);
}
