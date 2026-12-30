using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ShopLoader.Manager.Core;

namespace ShopLoader.Manager
{
    /// <summary>Tab "Spielstände": Plätze im Spiel, Sicherungen anlegen, benennen, löschen, importieren, zurückholen.</summary>
    public partial class MainWindow
    {
        private static readonly int[] KeepChoices = { 10, 20, 50, 100 };
        private List<SaveBackupVM> _allSaves = new List<SaveBackupVM>();
        private SaveInfoCache _saveInfos;
        private bool _settingKeep;
        private int _savesRun;

        private void InitSaves()
        {
            BackupNowButton.Click += async (_, _) => await BackupNow();
            ImportSaveButton.Click += async (_, _) => await ImportSave();
            RefreshSavesButton.Click += async (_, _) => await LoadSaves();
            OpenSaveDirButton.Click += (_, _) => OpenPath(SaveBackups.SaveDir);
            OpenBackupDirButton.Click += (_, _) => OpenPath(new SaveBackups(_vm.GamePath ?? "").BackupRoot);
        }

        private async Task LoadSaves()
        {
            int run = ++_savesRun;
            if (!Game.IsValidPath(_vm.GamePath))
            {
                _allSaves.Clear();
                _vm.LiveSlots.Clear();
                _vm.NoSavesText = "Bitte zuerst unter „Einstellungen“ den Spielordner wählen.";
                ShowSaves();
                return;
            }
            var sb = new SaveBackups(_vm.GamePath);
            _settingKeep = true;
            int keep = sb.Keep;
            _vm.KeepIndex = Math.Max(0, Array.FindLastIndex(KeepChoices, k => k <= keep));
            _settingKeep = false;
            if (_allSaves.Count == 0) _vm.NoSavesText = "Sicherungen werden gelesen ...";
            _vm.SavesInfo = "Bei jedem Spielstart sichert TheosModLoader automatisch, wenn seit dem letzten Mal gespeichert wurde. Vor dem Zurückholen wird der jetzige Stand gesichert.";

            var broken = new List<string>();
            List<LiveSlotVM> live;
            List<SaveBackupVM> all;
            try
            {
                (live, all) = await Task.Run(() =>
                {
                    var l = Enumerable.Range(0, 4).Select(ReadLive).ToList();
                    var cache = _saveInfos ??= new SaveInfoCache();
                    var backups = sb.List(broken);
                    var vms = new List<SaveBackupVM>();
                    foreach (var b in backups)
                    {
                        Dictionary<int, SaveInfo> infos;
                        try { infos = cache.Get(b); }
                        catch (Exception ex) when (ex is IOException || ex is InvalidDataException) { broken.Add(Path.GetFileName(b.Path)); continue; }
                        vms.Add(new SaveBackupVM { Backup = b, Slots = b.Slots.Select(s => new SaveSlotVM { Backup = b, Slot = s, Info = infos.GetValueOrDefault(s) }).ToList() });
                    }
                    try { cache.Save(backups); } catch (IOException) { }
                    return (l, vms);
                });
            }
            catch (Exception ex)
            {
                Log("Fehler beim Lesen der Spielstände: " + ex.Message);
                return;
            }
            if (run != _savesRun) return; // inzwischen neu gestartet
            _vm.LiveSlots.Clear();
            foreach (var l in live) _vm.LiveSlots.Add(l);
            _allSaves = all;
            if (broken.Count > 0) _vm.SavesInfo += "\nNicht lesbar: " + string.Join(", ", broken);
            ShowSaves();
        }

        private static LiveSlotVM ReadLive(int slot)
        {
            string dir = SaveBackups.SaveDir;
            var file = new[] { ".json", ".gd" }.Select(x => new FileInfo(Path.Combine(dir, $"savedGames_Release{slot}{x}"))).FirstOrDefault(f => f.Exists);
            if (file == null) return new LiveSlotVM { Slot = slot };
            SaveInfo info = null;
            try { info = SaveInfo.FromDir(dir, slot); } catch (IOException) { }
            return new LiveSlotVM { Slot = slot, Saved = file.LastWriteTime, Info = info };
        }

        private void ShowSaves()
        {
            int? only = _vm.SaveFilter > 0 ? _vm.SaveFilter - 1 : null;
            _vm.Saves.Clear();
            foreach (var b in _allSaves)
            {
                if (only == null) _vm.Saves.Add(b);
                else if (b.Backup.Slots.Contains(only.Value))
                    _vm.Saves.Add(new SaveBackupVM { Backup = b.Backup, Slots = b.Slots.Where(s => s.Slot == only).ToList() });
            }
            _vm.NoSaves = _vm.Saves.Count == 0;
            if (_vm.NoSaves && Game.IsValidPath(_vm.GamePath))
                _vm.NoSavesText = only == null ? "Noch keine Sicherungen. Mit „Jetzt sichern“ legst du die erste an." : "Von diesem Platz gibt es noch keine Sicherung.";
        }

        private void ChangeKeep()
        {
            if (_settingKeep || _vm.KeepIndex < 0 || !Game.IsValidPath(_vm.GamePath)) return;
            try
            {
                int n = KeepChoices[_vm.KeepIndex];
                new SaveBackups(_vm.GamePath).Keep = n;
                Log($"Ab dem nächsten Spielstart bleiben die letzten {n} automatischen Sicherungen. Benannte bleiben immer.");
            }
            catch (Exception ex) { Log("Fehler: " + ex.Message); }
        }

        /// <summary>Führt eine Aktion im Hintergrund aus, zeigt Fehler an und liest die Liste neu ein.</summary>
        private async Task SaveAction(string busy, Func<SaveBackups, string> work)
        {
            if (_vm.Busy) { Log("Bitte warten, bis die laufende Aktion fertig ist."); return; }
            if (!Game.IsValidPath(_vm.GamePath)) { Log("Bitte zuerst den Spielordner wählen."); return; }
            var sb = new SaveBackups(_vm.GamePath);
            _vm.Busy = true;
            _vm.BusyText = busy + " ...";
            string error = null;
            try { Log(await Task.Run(() => work(sb))); }
            catch (Exception ex) { error = ex.Message; Log("Fehler: " + error); }
            finally
            {
                _vm.Busy = false;
                _vm.BusyText = "";
            }
            await LoadSaves();
            if (error != null) await Dialogs.Info(this, busy + ": hat nicht geklappt", error);
        }

        private async Task BackupNow()
        {
            string hint = Game.IsRunning() ? "\n\nDas Spiel läuft gerade. Gesichert wird, was zuletzt gespeichert wurde." : "";
            string name = await Dialogs.Ask(this, "Jetzt sichern", "Sichert alle Spielstände samt den Speicherdateien deiner Mods. Unter welchem Namen?" + hint, "Eigene Sicherung");
            if (name == null) return;
            await SaveAction("Spielstände werden gesichert", sb => "Gesichert: " + Path.GetFileName(sb.Create(name)));
        }

        private async Task ImportSave()
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Sicherung wählen", AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("Spielstand-Sicherung (ZIP)") { Patterns = new[] { "*.zip" } } },
            });
            string p = files.FirstOrDefault()?.TryGetLocalPath();
            if (p == null) return;
            await SaveAction("Sicherung wird importiert", sb => "Importiert: " + Path.GetFileName(sb.Import(p)) + ". Im Spiel ist sie erst nach „Zurückholen“.");
        }

        private async void OnRestoreSave(object sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is SaveSlotVM s) await RestoreSave(s.Backup, s.Slot);
        }

        private async void OnRestoreAllSaves(object sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is SaveBackupVM b) await RestoreSave(b.Backup, null);
        }

        private async Task RestoreSave(SaveBackups.Backup b, int? slot)
        {
            string what = slot == null ? "Alle Spielstände dieser Sicherung" : SaveBackups.SlotName(slot.Value);
            string text = $"{what} auf den Stand vom {b.Time:dd.MM.yyyy HH:mm} zurücksetzen?\n\nDer jetzige Stand wird vorher gesichert.";
            if (!b.HasModFiles) text += "\n\nDiese alte Sicherung enthält die Speicherdateien anderer Mods nicht. Was Mods wie Keller oder Zusatzräume gespeichert haben, bleibt auf dem heutigen Stand und passt vielleicht nicht zum alten Spielstand.";
            if (!await Dialogs.Confirm(this, "Spielstand zurückholen", text, "Zurückholen")) return;
            await SaveAction("Spielstand wird zurückgeholt", sb =>
            {
                var r = sb.Restore(b, slot);
                return $"{what}: Stand vom {b.Time:dd.MM. HH:mm} zurückgeholt ({r.Files} Dateien)." + (r.Safety != null ? " Der vorherige Stand liegt als Sicherung in der Liste." : "");
            });
        }

        private async void OnRenameSave(object sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is not SaveBackupVM vm) return;
            string name = await Dialogs.Ask(this, "Sicherung benennen", "Benannte Sicherungen werden nie automatisch gelöscht.", vm.Backup.Note ?? "");
            if (name == null) return;
            await SaveAction("Sicherung wird benannt", sb => { sb.Rename(vm.Backup, name); return "Sicherung heißt jetzt: " + SaveBackups.CleanNote(name); });
        }

        private async void OnDeleteSave(object sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is not SaveBackupVM vm) return;
            if (!await Dialogs.Confirm(this, "Sicherung löschen", $"„{vm.Title}“ endgültig löschen?\n\nDie Spielstände im Spiel bleiben, wie sie sind.", "Löschen")) return;
            await SaveAction("Sicherung wird gelöscht", sb => { sb.Delete(vm.Backup); return $"Sicherung „{vm.Title}“ gelöscht."; });
        }
    }
}
