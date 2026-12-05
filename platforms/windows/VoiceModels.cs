using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Margin
{
    // Settings > Voice models: every local speech model with its speed and size, an Install button (Setup-Voice.ps1 in the
    // background) and a Delete button that removes the model from this computer completely.
    internal static class VoiceModels
    {
        private sealed class Model
        {
            public string Name, Folder, Engine, Group, Key, Speed, Size;
            public Func<bool> Installed;
        }

        private static string Root { get { return Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..")); } }
        private static string Tools(string name) { return Path.Combine(Root, "tools", name); }

        private static readonly Model[] Models =
        {
            new Model { Name = "Parakeet TDT 0.6B · fastest, English only (ONNX Runtime on your graphics card)", Folder = Tools("parakeet"), Engine = "Parakeet", Group = "ONNX", Key = "Parakeet", Installed = () => Parakeet.Installed,
                Speed = "About 55-68x real time on an NVIDIA GPU, 5x on basic graphics (any Windows graphics card). 2.0% word errors on an Indian-accented lecture test.",
                Size = "About 2.6 GB download, 2.8 GB on disk." },
            new Model { Name = "Whisper Large v3 Turbo · any language (whisper.cpp)", Folder = Tools("whisper"), Engine = "Whisper", Group = "Whisper", Key = "Whisper", Installed = () => new Whisper().Ready,
                Speed = "About 15-20x real time on an NVIDIA GPU, much slower without one. 2.3-2.8% word errors on the same test. Hindi and Hinglish too.",
                Size = "About 1.0 GB download with an NVIDIA card (0.6 GB without), 1.3 GB on disk." },
            new Model { Name = "Nemotron 0.6B · live text while you listen, English (Sherpa-ONNX on the processor)", Folder = Tools("sherpa"), Engine = "Sherpa", Group = "ONNX", Key = "Nemotron", Installed = () => SherpaRecognizer.Installed,
                Speed = "Shows the words while you listen, on the processor; the question is ready the moment you stop.",
                Size = "About 0.5 GB download, 0.7 GB on disk." }
        };

        /// <summary>Folders marked for deletion while their files were in use are removed at the next start.</summary>
        public static void FinishPendingDeletes()
        {
            foreach (var model in Models)
            {
                string marker = model.Folder + ".delete";
                if (!File.Exists(marker)) continue;
                try { if (Directory.Exists(model.Folder)) Directory.Delete(model.Folder, true); File.Delete(marker); }
                catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        private static long FolderBytes(string folder)
        {
            try { return Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length) : 0; }
            catch (IOException) { return 0; } catch (UnauthorizedAccessException) { return 0; }
        }

        /// <summary>The models of one engine: pick one (only installed ones can be picked), install or delete each.</summary>
        public static UIElement List(Window owner, string group, Func<string> selected, Action<string> select, Action changed)
        {
            var stack = new StackPanel();
            string name = "model-" + Guid.NewGuid().ToString("N");
            foreach (var model in Models.Where(m => m.Group == group)) stack.Children.Add(Row(owner, model, name, selected, select, changed));
            var note = View.Text("Grey = not installed. Delete removes a model and all its files from this computer.", 11, "Secondary");
            View.Pad(note, 8);
            stack.Children.Add(note);
            return stack;
        }

        private static UIElement Row(Window owner, Model model, string radioGroup, Func<string> selected, Action<string> select, Action changed)
        {
            var row = new StackPanel();
            View.Pad(row, 10);
            var pick = new RadioButton { GroupName = radioGroup, Content = View.Text(model.Name, 13, "Ink", true), VerticalContentAlignment = VerticalAlignment.Center };
            pick.Checked += (sender, args) => { if (selected() != model.Key) select(model.Key); };
            row.Children.Add(pick);
            var speed = View.Text("Speed: " + model.Speed, 12, "Secondary");
            var size = View.Text("Size: " + model.Size, 12, "Secondary");
            var state = View.Text("", 12, "Accent");
            View.Pad(speed, 3);
            View.Pad(size, 2);
            View.Pad(state, 4);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            View.Pad(buttons, 6);
            Button install = null, remove = null;
            Action refresh = () =>
            {
                bool there = model.Installed();
                long bytes = FolderBytes(model.Folder);
                bool pending = File.Exists(model.Folder + ".delete");
                state.Text = pending ? "Deleted. The last files are removed when Rishi restarts." : there ? string.Format("Installed ✓ · {0:0.0} GB on disk", bytes / 1e9) : bytes > 0 ? "Partly installed. Install finishes it, Delete removes it." : "Not installed.";
                pick.IsEnabled = there && !pending;
                pick.Opacity = pick.IsEnabled ? 1 : 0.45;
                pick.IsChecked = selected() == model.Key;
                install.Content = there ? "Installed ✓" : "Install";
                install.IsEnabled = !there && !pending;
                remove.IsEnabled = bytes > 0 && !pending;
            };
            install = View.Button("Install", () =>
            {
                string script = Path.Combine(Root, "Setup-Voice.ps1");
                if (!File.Exists(script)) { MessageBox.Show(owner, "Voice setup is missing. Open the Rishi installer to repair this copy.", "Install " + model.Name, MessageBoxButton.OK, MessageBoxImage.Error); return; }
                if (MessageBox.Show(owner, "Install " + model.Name + "?\n\n" + model.Size + "\n\nIt is saved in " + model.Folder + ".", "Install voice model", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                bool nvidia = Cli.Find("nvidia-smi") != null || File.Exists(Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"));
                string args = "-NoProfile -ExecutionPolicy Bypass -File " + Cli.Quote(script) + " -Engine " + model.Engine + (model.Engine == "Whisper" && nvidia ? " -Cuda" : "");
                var process = new Process { StartInfo = new ProcessStartInfo("powershell.exe", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Root }, EnableRaisingEvents = true };
                string last = "";
                DataReceivedEventHandler show = (sender, e) =>
                {
                    if (string.IsNullOrWhiteSpace(e.Data)) return;
                    last = e.Data.Trim();
                    owner.Dispatcher.BeginInvoke(new Action(() => state.Text = "Installing: " + last));
                };
                process.OutputDataReceived += show;
                process.ErrorDataReceived += show;
                process.Exited += (sender, e) => owner.Dispatcher.BeginInvoke(new Action(() =>
                {
                    int code = process.ExitCode;
                    process.Dispose();
                    refresh();
                    if (code != 0) state.Text = "Install failed: " + last;
                    changed();
                }));
                install.IsEnabled = remove.IsEnabled = false;
                state.Text = "Installing...";
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            });
            remove = View.Button("Delete", () =>
            {
                if (MessageBox.Show(owner, "Delete " + model.Name + " from this computer?\n\nAll its files in " + model.Folder + " are removed. You can install it again later.", "Delete voice model", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
                if (model.Engine == "Whisper") WhisperWorker.Release();
                if (model.Engine == "Parakeet") Parakeet.Stop();
                try { Directory.Delete(model.Folder, true); }
                catch (Exception error)
                {
                    if (!(error is IOException) && !(error is UnauthorizedAccessException)) throw;
                    File.WriteAllText(model.Folder + ".delete", "Remove this folder at the next start.");
                }
                refresh();
                changed();
            }, "Quiet");
            remove.Margin = new Thickness(8, 0, 0, 0);
            buttons.Children.Add(install);
            buttons.Children.Add(remove);
            foreach (var item in new UIElement[] { speed, size, state, buttons }) row.Children.Add(item);
            refresh();
            return row;
        }
    }
}
