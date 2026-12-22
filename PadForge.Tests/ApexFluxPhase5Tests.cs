using System;
using System.Collections.Generic;
using System.IO;
using PadForge.Engine.ApexFlux;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    public sealed class ApexFluxPhase5Tests
    {
        [Fact]
        public void CuratedGamePresetsMatchKnownExecutablesAndSetAudioAssistByDualSenseTier()
        {
            Assert.True(ApexFluxPresets.TryMatchExecutable(@"D:\Games\WWM\wwm.exe", out var wwm));
            Assert.Equal("game:where-winds-meet", wwm.Id);
            Assert.Equal(DualSenseSupportTier.Partial, wwm.DualSenseTier);
            Assert.True(wwm.RecommendedAudioAssist);

            Assert.True(ApexFluxPresets.TryMatchExecutable(@"C:\Games\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe", out var cp77));
            Assert.Equal(DualSenseSupportTier.Full, cp77.DualSenseTier);
            Assert.False(cp77.RecommendedAudioAssist);

            Assert.True(ApexFluxPresets.TryMatchExecutable(@"D:\SteamLibrary\steamapps\common\Silksong\Silksong.exe", out var silksong));
            Assert.Equal(DualSenseSupportTier.None, silksong.DualSenseTier);
            Assert.True(silksong.RecommendedAudioAssist);

            Assert.True(ApexFluxPresets.TryMatchExecutable("PBZero-Win64-Shipping.exe", out var pb0));
            Assert.Equal("game:phantom-blade-zero", pb0.Id);

            Assert.False(ApexFluxPresets.TryMatchExecutable("notepad.exe", out _));
        }

        [Fact]
        public void SteamVdfAndEpicManifestParsersExtractLibraryPathsAndLaunchExes()
        {
            const string vdf = @"
""libraryfolders""
{
    ""0""
    {
        ""path""        ""C:\\Program Files (x86)\\Steam""
    }
    ""1""
    {
        ""path""        ""D:\\SteamLibrary""
    }
}";
            var paths = ApexFluxGameLibraryScanner.ParseSteamLibraryPaths(vdf);
            Assert.Equal(2, paths.Count);
            Assert.Equal(@"C:\Program Files (x86)\Steam", paths[0]);
            Assert.Equal(@"D:\SteamLibrary", paths[1]);

            const string epicJson = @"{
                ""DisplayName"": ""Cyberpunk 2077"",
                ""InstallLocation"": ""D:\\EpicGames\\Cyberpunk2077"",
                ""LaunchExecutable"": ""bin/x64/Cyberpunk2077.exe""
            }";
            Assert.True(ApexFluxGameLibraryScanner.TryParseEpicManifestJson(epicJson, out string name, out string exe, out string installLoc));
            Assert.Equal("Cyberpunk 2077", name);
            Assert.Equal(@"D:\EpicGames\Cyberpunk2077", installLoc);
            Assert.EndsWith("Cyberpunk2077.exe", exe, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void ThreeTierMatchingMatchesGenericUnrealExeByManifestOrFolderAndBalancedDefaultsAudioAssistOn()
        {
            // Generic Unreal binary matched via Tier 1 (store manifest DisplayName)
            Assert.True(ApexFluxPresets.TryMatchGame("007 First Light", "007FL", @"D:\SteamLibrary\common\007FL\Game-Win64-Shipping.exe", out var bond));
            Assert.Equal("game:007-first-light", bond.Id);

            // Matched via Tier 2 (folder name)
            Assert.True(ApexFluxPresets.TryMatchGame(null, "Hollow Knight Silksong", @"E:\Games\Hollow Knight Silksong\game.exe", out var silk));
            Assert.Equal("game:silksong", silk.Id);

            // Genre inference + Balanced fallback with Hybrid Audio Assist ON by default
            var racing = ApexFluxPresets.InferGenrePreset("Forza Horizon 5", "ForzaHorizon5", "ForzaHorizon5.exe");
            Assert.Equal(ApexFluxGenre.RacingSim, racing.Genre);

            var unknown = ApexFluxPresets.InferGenrePreset("My Indie Game", "MyIndie", "indie.exe");
            Assert.Equal(ApexFluxGenre.Balanced, unknown.Genre);
            Assert.True(unknown.RecommendedAudioAssist);
        }

        [Fact]
        public void HotkeyParserDefaultsToCtrlShiftF10AndParsesCustomShortcuts()
        {
            var def = ApexFluxHotkeyParser.ParseOrDefault(null);
            Assert.Equal("Ctrl+Shift+F10", def.DisplayText);
            Assert.True(def.Ctrl && def.Shift && !def.Alt);
            Assert.Equal(0x79, def.VirtualKey);

            Assert.Equal("Ctrl+Shift+F11", ApexFluxHotkeyParser.DefaultWeaponSkip.DisplayText);
            Assert.Equal("Ctrl+Shift+F12", ApexFluxHotkeyParser.DefaultWeapon.DisplayText);

            var custom = ApexFluxHotkeyParser.ParseOrDefault("alt + f10");
            Assert.Equal("Alt+F10", custom.DisplayText);
            Assert.True(!custom.Ctrl && !custom.Shift && custom.Alt);
            Assert.Equal(0x79, custom.VirtualKey);

            var invalid = ApexFluxHotkeyParser.ParseOrDefault("not-a-key");
            Assert.Equal("Ctrl+Shift+F10", invalid.DisplayText);
        }

        [Fact]
        public void CustomFolderScannerIgnoresUtilityExesAndMatchesCuratedGamePreset()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "apexflux_scan_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                string gameDir = Path.Combine(tempRoot, "Where Winds Meet", "Engine", "Binaries", "Win64r");
                Directory.CreateDirectory(gameDir);
                File.WriteAllBytes(Path.Combine(tempRoot, "Where Winds Meet", "unins000.exe"), new byte[1024]);
                File.WriteAllBytes(Path.Combine(tempRoot, "Where Winds Meet", "UnityCrashHandler64.exe"), new byte[2048]);
                File.WriteAllBytes(Path.Combine(gameDir, "wwm.exe"), new byte[512]);

                var results = new List<DiscoveredGame>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                ApexFluxGameLibraryScanner.ScanCustomRootFolder(tempRoot, "GOG/Custom", results, seen);

                Assert.Single(results);
                Assert.Equal("game:where-winds-meet", results[0].MatchedPresetId);
                Assert.EndsWith("wwm.exe", results[0].ExecutablePath, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }

        [Fact]
        public void AutoCalibratorAccumulatesMultiplePassesAndDifferentiatesQuietVsLoudMixes()
        {
            var quietCal = new ApexFluxAutoCalibrator();
            quietCal.StartPass(1000);
            for (int i = 0; i < 40; i++)
            {
                var frame = new AudioHapticDspFrame(
                    TimestampMs: 1000 + i * 20,
                    SubBassEnergy: 0.008f, MidBassEnergy: 0.012f,
                    FastEnvelope: i % 5 == 0 ? 0.014f : 0.004f,
                    SlowFloor: 0.004f,
                    TransientRatio: i % 5 == 0 ? 2.2f : 1.0f,
                    GateOpen: i % 5 == 0,
                    GateGain: i % 5 == 0 ? 0.4f : 0f,
                    MenuAttenuation: 1f,
                    LeftGripTarget: 0f, RightGripTarget: 0f,
                    TriggerTensionTarget: 0f, TriggerRattleTarget: 0f);
                quietCal.RecordFrame(in frame);
            }
            var pass1 = quietCal.StopPass(2000);
            Assert.True(pass1.HasEnoughData);
            Assert.Equal(1, pass1.PassCount);

            // Second incremental pass adds more frames rather than wiping Pass 1.
            quietCal.StartPass(3000);
            for (int i = 0; i < 30; i++)
            {
                var frame = new AudioHapticDspFrame(
                    TimestampMs: 3000 + i * 20,
                    SubBassEnergy: 0.01f, MidBassEnergy: 0.014f,
                    FastEnvelope: i % 4 == 0 ? 0.016f : 0.005f,
                    SlowFloor: 0.005f,
                    TransientRatio: i % 4 == 0 ? 2.4f : 1.0f,
                    GateOpen: i % 4 == 0,
                    GateGain: i % 4 == 0 ? 0.5f : 0f,
                    MenuAttenuation: 1f,
                    LeftGripTarget: 0f, RightGripTarget: 0f,
                    TriggerTensionTarget: 0f, TriggerRattleTarget: 0f);
                quietCal.RecordFrame(in frame);
            }
            var pass2 = quietCal.StopPass(4000);
            Assert.Equal(2, pass2.PassCount);
            Assert.Equal(70, pass2.TotalFrames);
            Assert.True(pass2.RecommendedSensitivity >= 4.0, $"Expected quiet combat sensitivity >= 4.0, got {pass2.RecommendedSensitivity}");
            Assert.Equal(85, pass2.RecommendedGripGainPercent);

            // Loud booming mix should recommend lower sensitivity and lower grip gain.
            var loudCal = new ApexFluxAutoCalibrator();
            loudCal.StartPass(1000);
            for (int i = 0; i < 60; i++)
            {
                var frame = new AudioHapticDspFrame(
                    TimestampMs: 1000 + i * 20,
                    SubBassEnergy: 0.12f, MidBassEnergy: 0.09f,
                    FastEnvelope: i % 4 == 0 ? 0.16f : 0.03f,
                    SlowFloor: 0.03f,
                    TransientRatio: i % 4 == 0 ? 3.8f : 1.0f,
                    GateOpen: i % 4 == 0,
                    GateGain: i % 4 == 0 ? 0.9f : 0f,
                    MenuAttenuation: 1f,
                    LeftGripTarget: 0f, RightGripTarget: 0f,
                    TriggerTensionTarget: 0f, TriggerRattleTarget: 0f);
                loudCal.RecordFrame(in frame);
            }
            var loudRes = loudCal.StopPass(2500);
            Assert.True(loudRes.RecommendedSensitivity < pass2.RecommendedSensitivity);
            Assert.Equal(65, loudRes.RecommendedGripGainPercent);

            quietCal.Reset();
            Assert.Equal(0, quietCal.PassCount);
            Assert.Equal(0, quietCal.TotalFrames);
        }

        [Fact]
        public void AutoCalibratorQuietFollowUpPassRecoversFromLoudHeavyPass()
        {
            var cal = new ApexFluxAutoCalibrator();

            // Pass 1: long heavy weapon pass with loud impacts (energy 0.08).
            cal.StartPass(1000);
            for (int i = 0; i < 120; i++)
            {
                var frame = new AudioHapticDspFrame(
                    TimestampMs: 1000 + i * 20,
                    SubBassEnergy: 0.06f, MidBassEnergy: 0.05f,
                    FastEnvelope: i % 4 == 0 ? 0.08f : 0.015f,
                    SlowFloor: 0.015f,
                    TransientRatio: i % 4 == 0 ? 3.5f : 1.0f,
                    GateOpen: i % 4 == 0,
                    GateGain: i % 4 == 0 ? 0.8f : 0f,
                    MenuAttenuation: 1f,
                    LeftGripTarget: 0f, RightGripTarget: 0f,
                    TriggerTensionTarget: 0f, TriggerRattleTarget: 0f);
                cal.RecordFrame(in frame);
            }
            var pass1 = cal.StopPass(4000);
            Assert.True(pass1.RecommendedSensitivity <= 2.5, $"Expected heavy pass <= 2.5, got {pass1.RecommendedSensitivity}");

            // Pass 2: shorter light-weapon pass (energy 0.032), even with TransientRatio suppressed
            // by a low active sensitivity feedback loop.
            cal.StartPass(5000);
            for (int i = 0; i < 40; i++)
            {
                var frame = new AudioHapticDspFrame(
                    TimestampMs: 5000 + i * 20,
                    SubBassEnergy: 0.015f, MidBassEnergy: 0.025f,
                    FastEnvelope: i % 4 == 0 ? 0.032f : 0.008f,
                    SlowFloor: 0.008f,
                    TransientRatio: 0.9f, // Simulated low active sensitivity suppression
                    GateOpen: false,
                    GateGain: 0f,
                    MenuAttenuation: 1f,
                    LeftGripTarget: 0f, RightGripTarget: 0f,
                    TriggerTensionTarget: 0f, TriggerRattleTarget: 0f);
                cal.RecordFrame(in frame);
            }
            var pass2 = cal.StopPass(6500);
            Assert.True(pass2.RecommendedSensitivity >= 4.0, $"Expected quiet follow-up pass to recover >= 4.0, got {pass2.RecommendedSensitivity}");
        }

        [Fact]
        public void DeviceSlotConfigAppliesPresetParametersCleanly()
        {
            var cfg = new DeviceSlotConfig();
            var wwm = ApexFluxPresets.FindById("game:where-winds-meet");
            Assert.NotNull(wwm);

            cfg.ApplyApexFluxPreset(wwm);

            Assert.Equal("game:where-winds-meet", cfg.ApexFluxSelectedPresetId);
            Assert.Equal(wwm.TransientSensitivity, cfg.ApexFluxTransientSensitivity);
            Assert.Equal(wwm.PullDeadzonePercent, cfg.ApexFluxPullDeadzonePercent);
            Assert.Equal(wwm.MaxTriggerForcePercent, cfg.ApexFluxMaxTriggerForcePercent);
            Assert.Equal(wwm.GripGainPercent, cfg.ApexFluxGripGainPercent);
            Assert.Equal(wwm.HoldoverMs, cfg.ApexFluxHoldoverMs);
            Assert.Equal(wwm.RecommendedAudioAssist, cfg.ApexFluxAudioAssistInDualSense);
        }

        [Fact]
        public void StartupHelperBuildsValidTaskSchedulerXmlWithWorkingDirAndNoBatteryBlock()
        {
            string xml = PadForge.Common.StartupHelper.TaskXml(@"D:\Apps\ApexFlux\PadForge.exe", "S-1-5-21-1000");
            Assert.Contains("<WorkingDirectory>D:\\Apps\\ApexFlux</WorkingDirectory>", xml);
            Assert.Contains("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>", xml);
            Assert.Contains("<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>", xml);
            Assert.Contains("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>", xml);
            Assert.Contains("<RunLevel>HighestAvailable</RunLevel>", xml);
            Assert.Contains("<Priority>4</Priority>", xml);
            Assert.Contains("<UserId>S-1-5-21-1000</UserId>", xml);
        }

        [Fact]
        public void NonGameDesktopAppsAreRejectedFromGamePinning()
        {
            Assert.True(PadForge.Common.Input.UserEffectsDispatcher.IsDesktopOrNonGameExe(@"C:\Users\pc\AppData\Local\Programs\Antigravity\Antigravity.exe"));
            Assert.True(PadForge.Common.Input.UserEffectsDispatcher.IsDesktopOrNonGameExe(@"C:\Program Files\Google\Chrome\Application\chrome.exe"));
            Assert.True(PadForge.Common.Input.UserEffectsDispatcher.IsDesktopOrNonGameExe(@"C:\Program Files (x86)\Steam\steam.exe"));
            Assert.False(PadForge.Common.Input.UserEffectsDispatcher.IsDesktopOrNonGameExe(@"C:\Program Files (x86)\Steam\steamapps\common\Where Winds Meet\Engine\Binaries\Win64r\wwm.exe"));
        }

        [Fact]
        public void ApplyDirectCommandKeepsTriggerEngineStateInSyncSoClearAlwaysEmitsNormal()
        {
            var sent = new List<PadForge.Engine.Flydigi.FlydigiTriggerCommand>();
            var engine = new PadForge.Engine.Flydigi.FlydigiTriggerEngine(true, c => sent.Add(c));

            engine.ApplyDirectCommand(new PadForge.Engine.Flydigi.FlydigiTriggerCommand(
                PadForge.Engine.Flydigi.FlydigiTriggerSide.Left,
                PadForge.Engine.Flydigi.FlydigiTriggerMode.Race,
                60, 120));
            Assert.Single(sent);
            Assert.Equal(PadForge.Engine.Flydigi.FlydigiTriggerMode.Race, sent[0].Mode);

            // Subsequent Clear must NOT be deduplicated away — it must emit Normal (zero force).
            engine.Clear(PadForge.Engine.Flydigi.FlydigiTriggerSide.Left);
            Assert.Equal(2, sent.Count);
            Assert.Equal(PadForge.Engine.Flydigi.FlydigiTriggerMode.Normal, sent[1].Mode);
        }

        [Fact]
        public void CalibrationStorePersistsAndRetrievesTimestampedSnapshotsPerPreset()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"apexflux_cal_{Guid.NewGuid():N}.json");
            try
            {
                var store = new ApexFluxCalibrationStore(tempFile);
                var s1 = store.AddSnapshot("game:where-winds-meet", 1, 4.2, 80, 8, 100, true, new DateTime(2026, 12, 15, 18, 0, 0));
                var s2 = store.AddSnapshot("game:where-winds-meet", 2, 4.5, 75, 8, 100, true, new DateTime(2026, 12, 15, 18, 10, 0));

                var reloaded = new ApexFluxCalibrationStore(tempFile);
                var list = reloaded.GetForPreset("game:where-winds-meet");
                Assert.Equal(2, list.Count);
                Assert.Equal(s2.Id, list[0].Id); // Newest first
                Assert.Equal("2026-12-15 18:10", list[0].TimestampDisplay);
                Assert.Equal(4.5, reloaded.GetLatestForPreset("game:where-winds-meet").Sensitivity);

                Assert.True(reloaded.DeleteSnapshot(s2.Id));
                Assert.Single(reloaded.GetForPreset("game:where-winds-meet"));
                Assert.Equal(s1.Id, reloaded.GetLatestForPreset("game:where-winds-meet").Id);
            }
            finally
            {
                try { File.Delete(tempFile); } catch { }
            }
        }

        [Fact]
        public void CustomPresetStoreCreatesOverwritesMatchesExeAndRejectsBuiltInOverwrite()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"apexflux_custom_{Guid.NewGuid():N}.json");
            try
            {
                var store = new ApexFluxCustomPresetStore(tempFile);
                Assert.Null(store.SaveOverwrite("game:where-winds-meet", 4.0, 8, 90, 80, 2000, true,
                    ApexFluxTriggerScheme.MeleeL2LightR2Heavy, ApexFluxSingleTriggerRole.LightAttack, ApexFluxSingleTriggerRole.HeavyAttack, false));

                var created = store.CreateNew("My WWM", "wwm.exe", 4.5, 8, 95, 80, 2000, true,
                    ApexFluxTriggerScheme.MeleeL2LightR2Heavy, ApexFluxSingleTriggerRole.LightAttack, ApexFluxSingleTriggerRole.HeavyAttack, false);
                Assert.True(ApexFluxCustomPresetStore.IsCustomPresetId(created.Id));

                var updated = store.SaveOverwrite(created.Id, 5.2, 6, 100, 85, 2200, true,
                    ApexFluxTriggerScheme.Custom, ApexFluxSingleTriggerRole.LightAttack, ApexFluxSingleTriggerRole.HeavyAttack, false);
                Assert.NotNull(updated);
                Assert.Equal(5.2, updated.TransientSensitivity);
                Assert.Equal("My WWM", updated.DisplayName);

                var reloaded = new ApexFluxCustomPresetStore(tempFile);
                var byExe = reloaded.FindByExecutable(@"D:\Games\WWM\Engine\Binaries\Win64r\wwm.exe");
                Assert.NotNull(byExe);
                Assert.Equal(5.2, byExe.TransientSensitivity);
                Assert.Equal(ApexFluxTriggerScheme.Custom, byExe.TriggerScheme);

                Assert.False(reloaded.Delete(ApexFluxCustomPresetStore.DefaultCustomId));
                Assert.True(reloaded.Delete(created.Id));
                Assert.Null(reloaded.FindById(created.Id));
            }
            finally
            {
                try { File.Delete(tempFile); } catch { }
            }
        }
    }
}
