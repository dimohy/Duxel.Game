using System.Runtime.InteropServices;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;
using Duxel.Platform.Linux;
using Duxel.Platform.Windows;
using Duxel.GameStudio;

internal static partial class Program
{
    private sealed class TestFilm(string path) : TestProject(path), IStudioFilmProject
    {
        public bool HasFilm => true;
        public bool CanPrepareSound => false;
        public bool CanBake => false;
        public bool CanExport => false;
        public FilmDocument? FilmPlan => null;
        public string? FilmProblem => null;
        public string[] FilmSources => [];
        public StudioFilmOutput? LastFilm => null;
        public string? FilmProgress => null;
        public void StartFilm(StudioFilmAction action, int frame) { }
        public void CancelFilm() { }
    }

    /// <summary>Present only the frames a dialog asks for, as the application loop does. The picture must be final by then.</summary>
    private static void StudioDialogTests(string output)
    {
        const double refresh = 1d / 60;
        var idle = new UiInputState(new(-20, -20), false, false, false, false, false, false, 0, 0, [], [], default, default);
        string scene = Path.Combine(output, "dialog-test.yaml");
        new SceneEditor(StudioScenes.New("Canvas")).Save(scene);
        Run(new StudioScreen(SceneEditor.Open(scene), output), "editor");
        Run(new StudioScreen(SceneEditor.Open(scene), output) { Project = new TestFilm(scene) }, "film");
        File.Delete(scene);

        void Run(StudioScreen owned, string area)
        {
            using var screen = owned;
            using var linux = OperatingSystem.IsLinux() ? new LinuxPlatformTextBackend() : null;
            using var context = Context();
            var font = GameWindow.Options(screen, "Studio dialogs").Font;
            context.SetPlatformTextBackend(linux == null ? WindowsPlatformTextBackend.Instance : linux);
            context.SetDirectTextEnabled(true);
            context.SetDirectTextPrimaryFontPath(font.PrimaryFontPath);
            context.SetDirectTextSecondaryFontPath(font.SecondaryFontPath);
            context.SetDirectTextBaseFontSize(font.FontSize);
            context.SetTypographyFonts(font.Typography);
            var pointer = idle;

            byte[] Batch(params UiInputState[] inputs)
            {
                context.NewInputBatch(new((float)refresh, new(1440, 900), new(1, 1)), inputs, new(0, 0, 1440, 900), UiTextSettings.Default);
                context.Render(screen);
                using var data = context.GetDrawData();
                var image = new MemoryStream();
                foreach (var list in data.DrawLists)
                {
                    image.Write(MemoryMarshal.AsBytes(list.Vertices.AsSpan()));
                    image.Write(MemoryMarshal.AsBytes(list.Indices.AsSpan()));
                    // Each drawn text run has its own texture.
                    foreach (var command in list.Commands) image.Write(BitConverter.GetBytes((ulong)command.TextureId.Value));
                    if (list.RectFilledPrimitives is { } rectangles) image.Write(MemoryMarshal.AsBytes(rectangles.AsSpan()));
                }
                return image.ToArray();
            }
            bool Scheduled() => context.State.NextScheduledFrameTimeSeconds is { } next && next - context.State.TimeSeconds < .05;

            // Returns the number of follow-up frames requested after the input.
            int Settle(string step, params UiInputState[] inputs)
            {
                byte[] image = Batch(inputs);
                int frames = 0;
                for (; Scheduled() && frames < 10; frames++) image = Batch(pointer);
                if (frames == 10) throw new InvalidOperationException($"The {area} dialog keeps requesting frames after {step}.");
                for (int i = 0; i < 4; i++)
                    if (!Batch(pointer).AsSpan().SequenceEqual(image))
                        throw new InvalidOperationException($"The {area} dialog needed another frame after {step}.");
                return frames;
            }
            UiInputState Down(UiKey key, KeyModifiers mods = default) => pointer with { KeyEvents = [new(key, true, mods)], Modifiers = mods };
            UiInputState Up(UiKey key) => pointer with { KeyEvents = [new(key, false, default)] };
            void EditValue()
            {
                pointer = idle with { MousePosition = new(600, 440) };
                Settle("a press in the field", pointer with { LeftMousePressed = true, LeftMouseDown = true });
                Settle("a release in the field", pointer with { LeftMouseReleased = true });
            }

            for (int i = 0; i < 8; i++) Batch(idle);
            if (area == "editor")
            {
                // The profiler changes every frame, so show the console instead.
                Batch(idle with { MousePosition = new(1254, 680), LeftMousePressed = true, LeftMouseDown = true });
                Batch(idle with { MousePosition = new(1254, 680), LeftMouseReleased = true });
                if (!screen.ShowConsole) throw new InvalidOperationException("Could not open the console.");
            }
            Settle("start", idle);
            byte[] closed = Batch(idle);

            Check(Settle("opening", Down(UiKey.O, KeyModifiers.Ctrl)) > 0, $"Opening a prompt requests its second frame in the {area}");
            Settle("key release", Up(UiKey.O));
            byte[] opened = Batch(idle);
            EditValue();
            Settle("typing", pointer with { CharEvents = [new('q')] });
            foreach (var key in new[] { UiKey.LeftArrow, UiKey.Backspace, UiKey.Home, UiKey.Delete, UiKey.End })
            {
                Settle(key.ToString(), Down(key));
                Settle($"{key} release", Up(key));
            }
            Settle("Shift+Left", Down(UiKey.LeftArrow, KeyModifiers.Shift), Up(UiKey.LeftArrow));
            Settle("Undo", Down(UiKey.Z, KeyModifiers.Ctrl), Up(UiKey.Z));
            Check(!opened.AsSpan().SequenceEqual(closed) && !Batch(pointer).AsSpan().SequenceEqual(opened) &&
                context.State.HasActiveTextInput(), $"The {area} prompt accepts text and then waits for input");
            pointer = idle;
            Check(Settle("Escape", Down(UiKey.Escape)) > 0 && Batch(idle).AsSpan().SequenceEqual(closed), $"Escape removes the prompt from the {area} with the mouse still");
            Settle("key release", Up(UiKey.Escape));

            // Both edges can arrive in one input batch, before the presentation pass.
            Check(Settle("a batched shortcut", Down(UiKey.N, KeyModifiers.Ctrl), Up(UiKey.N)) > 0,
                $"A dialog opened by an input pass requests its next frame in the {area}");
            byte[] first = Batch(idle);
            Settle("Down", Down(UiKey.DownArrow));
            Settle("Tab", Up(UiKey.DownArrow), Down(UiKey.Tab));
            Check(!Batch(idle).AsSpan().SequenceEqual(first), $"Arrow and Tab keys move the choice in the {area}");
            Settle("hover", pointer = idle with { MousePosition = new(720, 450) });
            Settle("wheel", pointer with { MouseWheel = -1 });
            Settle("press", pointer with { MousePosition = new(720, 200), LeftMousePressed = true, LeftMouseDown = true });
            pointer = idle;
            Settle("release", pointer with { LeftMouseReleased = true });
            Check(Settle("batched Escape", Up(UiKey.Tab), Down(UiKey.Escape), Up(UiKey.Escape)) > 0 &&
                Batch(idle).AsSpan().SequenceEqual(closed), $"Closing in an input pass repaints the {area}");
            if (area == "film") return;

            Settle("opening", Down(UiKey.O, KeyModifiers.Ctrl));
            Settle("key release", Up(UiKey.O));
            EditValue();
            Settle("select", Down(UiKey.A, KeyModifiers.Ctrl), Up(UiKey.A));
            Settle("typing", pointer with { CharEvents = [.. "missing.yaml".Select(c => new UiCharEvent(c))] });
            byte[] typed = Batch(pointer);
            Check(Settle("a rejected value", Down(UiKey.Enter)) > 0 && screen.Error != null &&
                !Batch(pointer).AsSpan().SequenceEqual(typed), "A rejected value shows its error without more input");
            Settle("key release", Up(UiKey.Enter));
            pointer = idle;
            Settle("Escape", Down(UiKey.Escape));
            Check(Settle("key release", Up(UiKey.Escape)) == 0, "The editor is idle after the dialog closes");
        }
    }
}
