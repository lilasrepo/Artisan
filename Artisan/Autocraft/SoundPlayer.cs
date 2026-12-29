using Artisan.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.ImGuiFileDialog;
using ECommons;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.UI;
using NAudio.Wave;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Artisan.Autocraft
{
    public enum SoundKind
    {
        Chime,
        GameSound,
        AudioFile,
    }

    public class SoundChoice
    {
        public SoundKind Kind = SoundKind.Chime;
        public int GameSound = 1;
        public string AudioFile = string.Empty;
    }

    public static class SoundPlayer
    {
        private const int GameSoundCount = 16;
        private static readonly TimeSpan MaxClipLength = TimeSpan.FromSeconds(5);
        private const string AudioFileFilter = "Audio{.mp3,.wav,.m4a,.wma,.aiff}";

        private static readonly List<(WaveOutEvent Output, AudioFileReader Reader)> playing = [];
        private static readonly FileDialogManager fileDialog = new();

        private static string ChimePath => Path.Combine(Svc.PluginInterface.AssemblyLocation.Directory!.FullName, "Sounds", "Time Up.mp3");

        public static void Init() => Svc.PluginInterface.UiBuilder.Draw += fileDialog.Draw;

        public static void Dispose()
        {
            Svc.PluginInterface.UiBuilder.Draw -= fileDialog.Draw;
            lock (playing)
            {
                foreach (var (output, reader) in playing)
                {
                    output.Dispose();
                    reader.Dispose();
                }
                playing.Clear();
            }
        }

        public static void Play(SoundChoice sound)
        {
            try
            {
                switch (sound.Kind)
                {
                    case SoundKind.GameSound:
                        var effect = (uint)Math.Clamp(sound.GameSound, 1, GameSoundCount);
                        Svc.Framework.RunOnFrameworkThread(() => UIGlobals.PlayChatSoundEffect(effect));
                        Svc.Log.Debug($"Playing game sound effect <se.{effect}>");
                        break;
                    case SoundKind.AudioFile:
                        PlayFile(sound.AudioFile);
                        break;
                    default:
                        PlayFile(ChimePath);
                        break;
                }
            }
            catch (Exception ex)
            {
                ex.Log();
            }
        }

        private static void PlayFile(string path)
        {
            if (!File.Exists(path))
            {
                Svc.Log.Warning($"Sound file not found: {path}");
                return;
            }

            // Volume scales this sound's samples; the output device's volume is the whole game's
            var reader = new AudioFileReader(path) { Volume = Math.Clamp(P.Config.SoundVolume, 0f, 1f) };
            // porting-note: NAudio 2.2.1 (3.x is net10); its WaveOut must not be disposed from its own callback, as Release does.
            var output = new WaveOutEvent();
            output.Init(new FadedClip(reader, reader.TotalTime < MaxClipLength ? reader.TotalTime : MaxClipLength));
            output.PlaybackStopped += (_, _) => Release(output);
            lock (playing)
                playing.Add((output, reader));
            output.Play();
        }

        private sealed class FadedClip : ISampleProvider
        {
            private readonly ISampleProvider source;
            private readonly long totalFrames;
            private readonly long fadeInFrames;
            private readonly long fadeOutFrames;
            private long frame;

            public FadedClip(ISampleProvider source, TimeSpan length)
            {
                this.source = source;
                totalFrames = FramesIn(length);
                fadeInFrames = Math.Min(FramesIn(TimeSpan.FromMilliseconds(Math.Max(0, P.Config.SoundFadeInMs))), totalFrames / 2);
                fadeOutFrames = Math.Min(FramesIn(TimeSpan.FromMilliseconds(Math.Max(0, P.Config.SoundFadeOutMs))), totalFrames / 2);
            }

            public WaveFormat WaveFormat => source.WaveFormat;

            private long FramesIn(TimeSpan time) => (long)(time.TotalSeconds * WaveFormat.SampleRate);

            public int Read(float[] samples, int offset, int count)
            {
                var buffer = samples.AsSpan(offset, count);
                var channels = WaveFormat.Channels;
                var framesLeft = Math.Max(0, totalFrames - frame);
                var read = source.Read(samples, offset, (int)Math.Min(count / channels, framesLeft) * channels);

                for (var i = 0; i < read; i += channels, frame++)
                {
                    var gain = 1f;
                    if (frame < fadeInFrames)
                        gain = frame / (float)fadeInFrames;
                    if (totalFrames - frame < fadeOutFrames)
                        gain = MathF.Min(gain, (totalFrames - frame) / (float)fadeOutFrames);

                    for (var c = 0; c < channels && i + c < read; c++)
                        buffer[i + c] *= gain;
                }
                return read;
            }
        }

        private static void Release(WaveOutEvent output)
        {
            lock (playing)
            {
                var index = playing.FindIndex(x => x.Output == output);
                if (index < 0)
                    return;

                playing[index].Reader.Dispose();
                playing.RemoveAt(index);
            }
            output.Dispose();
        }

        internal static void DrawSoundSettings(string id)
        {
            DrawSoundToggle(id, SettingsStrings.PlaySoundAfterFinishingEndurance, ref P.Config.PlaySoundFinishEndurance, P.Config.RepeatFinishedSound);
            DrawSoundToggle(id, SettingsStrings.PlaySoundAfterFinishingAList, ref P.Config.PlaySoundFinishList, P.Config.ListFinishedSound);
            DrawSoundToggle(id, SettingsStrings.PlaySoundOnErrors, ref P.Config.PlaySoundError, P.Config.ErrorSound);

            if (P.Config.PlaySoundFinishEndurance || P.Config.PlaySoundFinishList || P.Config.PlaySoundError)
                DrawVolume(id);
        }

        internal static void DrawSoundToggle(string id, string label, ref bool enabled, SoundChoice sound)
        {
            if (Widgets.ToggleSwitchLabeled($"{label}###{id}{label}", ref enabled))
                P.Config.Save();
            if (enabled)
                using (Endurance.SubOption())
                    DrawSoundChoice($"{id}{label}", sound);
        }

        internal static void DrawVolume(string id)
        {
            ImGui.SetNextItemWidth(MathF.Min(Theme.Px(260f), ImGui.GetContentRegionAvail().X));
            if (ImGui.SliderFloat($"###{id}Volume", ref P.Config.SoundVolume, 0f, 1f, $"{SettingsStrings.Volume} %.2f"))
                P.Config.Save();
            ImGui.SameLine();
            if (ImGuiComponents.IconButton($"###{id}VolumePlay", FontAwesomeIcon.Play))
                Play(new SoundChoice());
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(SettingsStrings.PlaySound);
            ImGuiComponents.HelpMarker(SettingsStrings.SoundVolumeHelp);

            ImGui.SetNextItemWidth(MathF.Min(Theme.Px(260f), ImGui.GetContentRegionAvail().X));
            if (ImGui.SliderInt($"###{id}FadeIn", ref P.Config.SoundFadeInMs, 0, 2000, $"{SettingsStrings.SoundFadeIn} %d ms"))
                P.Config.Save();
            ImGui.SetNextItemWidth(MathF.Min(Theme.Px(260f), ImGui.GetContentRegionAvail().X));
            if (ImGui.SliderInt($"###{id}FadeOut", ref P.Config.SoundFadeOutMs, 0, 2000, $"{SettingsStrings.SoundFadeOut} %d ms"))
                P.Config.Save();
            ImGuiComponents.HelpMarker(SettingsStrings.SoundFadeHelp);
        }

        private static void DrawSoundChoice(string id, SoundChoice sound)
        {
            string[] kinds = [SettingsStrings.SoundChime, SettingsStrings.SoundGameEffect, SettingsStrings.SoundAudioFile];
            var kind = (int)sound.Kind;
            ImGui.SetNextItemWidth(MathF.Min(Theme.Px(200f), ImGui.GetContentRegionAvail().X));
            if (ImGui.Combo($"###{id}Kind", ref kind, kinds, kinds.Length))
            {
                sound.Kind = (SoundKind)kind;
                P.Config.Save();
            }

            if (sound.Kind == SoundKind.GameSound)
            {
                ImGui.SameLine();
                ImGui.SetNextItemWidth(Theme.Px(90f));
                var effect = Math.Clamp(sound.GameSound, 1, GameSoundCount) - 1;
                var effects = Enumerable.Range(1, GameSoundCount).Select(i => $"<se.{i}>").ToArray();
                if (ImGui.Combo($"###{id}GameSound", ref effect, effects, effects.Length))
                {
                    sound.GameSound = effect + 1;
                    P.Config.Save();
                }
            }

            ImGui.SameLine();
            if (ImGuiComponents.IconButton($"###{id}Play", FontAwesomeIcon.Play))
                Play(sound);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(SettingsStrings.PlaySound);
            if (sound.Kind == SoundKind.GameSound)
                ImGuiComponents.HelpMarker(SettingsStrings.SoundGameEffectHelp);

            if (sound.Kind != SoundKind.AudioFile)
                return;

            ImGui.SetNextItemWidth(MathF.Min(Theme.Px(320f), ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight() - ImGui.GetStyle().ItemSpacing.X));
            if (ImGui.InputTextWithHint($"###{id}File", @"C:\Sounds\done.mp3", ref sound.AudioFile, 500))
                P.Config.Save();
            ImGui.SameLine();
            if (ImGuiComponents.IconButton($"###{id}Browse", FontAwesomeIcon.FolderOpen))
            {
                var startDirectory = File.Exists(sound.AudioFile) ? Path.GetDirectoryName(sound.AudioFile) : null;
                fileDialog.OpenFileDialog(SettingsStrings.ChooseAudioFile, AudioFileFilter, (picked, paths) =>
                {
                    if (!picked || paths.Count == 0)
                        return;
                    sound.AudioFile = paths[0];
                    P.Config.Save();
                }, 1, startDirectory);
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(SettingsStrings.ChooseAudioFile);

            if (sound.AudioFile.Length > 0 && !File.Exists(sound.AudioFile))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.Warning);
                ImGui.TextWrapped(SettingsStrings.AudioFileNotFound);
                ImGui.PopStyleColor();
            }
        }
    }
}
