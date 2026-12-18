// <copyright file="InspectorCore.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace Inspector
{
    using GameHelper.Plugin;
    using GameHelper.Utils;
    using ImGuiNET;
    using Newtonsoft.Json;

    /// <summary>
    ///     Read-only game-state inspector. Serves queries over a current-user-only named pipe
    ///     (see <see cref="PipeServer" />); requests run on the render thread in <see cref="DrawUI" />.
    /// </summary>
    public sealed class InspectorCore : PCore<InspectorSettings>
    {
        private PipeServer? server;

        private string SettingPathname => Path.Join(this.DllDirectory, "config", "settings.txt");

        /// <inheritdoc />
        public override void OnEnable(bool isGameOpened)
        {
            if (File.Exists(this.SettingPathname))
            {
                var content = File.ReadAllText(this.SettingPathname);
                this.Settings = JsonConvert.DeserializeObject<InspectorSettings>(content) ?? new InspectorSettings();
            }

            this.server = new PipeServer(this.Settings.PipeName, Tools.Run);
        }

        /// <inheritdoc />
        public override void OnDisable()
        {
            this.server?.Dispose();
            this.server = null;
        }

        /// <inheritdoc />
        public override void SaveSettings()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(this.SettingPathname)!);
            File.WriteAllText(this.SettingPathname, JsonConvert.SerializeObject(this.Settings, Formatting.Indented));
        }

        /// <inheritdoc />
        public override void DrawSettings()
        {
            ImGui.TextWrapped(this.PluginText.T("plugin.description", string.Empty));
            ImGui.InputText(this.PluginText.Label("settings.pipe_name", "Pipe name", "PipeName"), ref this.Settings.PipeName, 64);
            ImGuiHelper.ToolTip("Takes effect after disabling and re-enabling the plugin.");
            ImGui.SliderInt(this.PluginText.Label("settings.budget_ms", "Per-frame time budget (ms)", "Budget"), ref this.Settings.FrameBudgetMs, 1, 50);
            var s = this.server;
            ImGui.Text($"{this.PluginText.T("settings.status", "Status")}: " + (s == null
                ? "stopped"
                : $"\\\\.\\pipe\\{this.Settings.PipeName} | client {(s.ClientConnected ? "connected" : "idle")} | served {s.Served}" +
                  (s.LastError.Length > 0 ? $" | last error: {s.LastError}" : string.Empty)));
        }

        /// <inheritdoc />
        public override void DrawUI()
        {
            this.server?.Drain(this.Settings.FrameBudgetMs);
        }
    }
}
