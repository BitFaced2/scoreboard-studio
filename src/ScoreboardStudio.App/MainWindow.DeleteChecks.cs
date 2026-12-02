using System.IO;
using System.Windows;
using System.Windows.Input;
using ScoreboardStudio.Core;

namespace ScoreboardStudio.App;

public partial class MainWindow
{
    private async Task DeleteSmokeTest(string directory)
    {
        Directory.CreateDirectory(directory);
        try
        {
            var args = Environment.GetCommandLineArgs();
            int fixture = Array.IndexOf(args, "--test-layout");
            if (fixture < 0 || fixture + 1 >= args.Length) throw new ArgumentException("Supply --test-layout.");
            OpenLayout(args[fixture + 1]);
            await Task.Delay(500); UpdateLayout();
            await CheckFieldDelete(directory);
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(directory, "delete-error.txt"), ex.ToString());
            Environment.ExitCode = 1;
        }
        finally { dirty = false; Close(); }
    }

    private async Task CheckFieldDelete(string directory)
    {
        var saved = fields.ToArray();
        var placements = saved.Select(f => (f.OutputRegion, f.OutputPlacementInitialized)).ToArray();
        var savedOutput = outputSettings;
        var selected = Selected;
        int tab = WorkspaceTabs.SelectedIndex;
        bool wasDirty = dirty;
        string title = SetupTitle.Text;
        void Require(bool value, string message) { if (!value) throw new Exception(message); }
        void Delete(UIElement target)
        {
            Require(target.Focus(), $"Could not focus the Delete test target: {((FrameworkElement)target).Name}.");
            target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this)!, 0, Key.Delete)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        }
        try
        {
            Activate();
            outputSettings = outputSettings with { Mode = "Combined" }; SyncComposition();
            for (int index = 0; index < 3; index++)
            {
                WorkspaceTabs.SelectedIndex = index; UpdateLayout();
                var candidate = new ScoreField { Name = "Delete shortcut test", Region = new(.1, .1, .1, .1) };
                fields.Add(candidate); SyncFields(); FieldList.SelectedItem = candidate; Changed();
                dirty = false;
                Delete(index == 0 ? BoxCanvas : index == 1 ? CompositionCanvas : FieldList);
                Require(!fields.Contains(candidate) && fields.Count == saved.Length && dirty,
                    $"Delete failed in tab {index}.");
                Require(cards.All(c => c.Id != candidate.Id), "Delete left an output card behind.");
                for (int attempt = 0; attempt < 30 && engine.Preview.Fields.ContainsKey(candidate.Id); attempt++)
                    await Task.Delay(50);
                Require(!engine.Preview.Fields.ContainsKey(candidate.Id), "Delete left the field in the processing plan.");
            }
            FieldList.SelectedItem = saved[0];
            Delete(FieldName);
            Require(fields.SequenceEqual(saved), "Delete in a text editor removed a field.");
            locked = true; Delete(FieldList); locked = false;
            Require(fields.SequenceEqual(saved), "Delete bypassed live lock.");
            drawing = true; Delete(FieldList); drawing = false;
            Require(fields.SequenceEqual(saved), "Delete removed a field while drawing.");
            FieldList.SelectedIndex = -1; dirty = false; Delete(FieldList);
            Require(fields.SequenceEqual(saved) && !dirty, "Delete with no selection changed the setup.");
            File.WriteAllText(Path.Combine(directory, "delete-checks.txt"),
                "PASS: routed Delete in all three tabs removes only the selected field and its output; text editing, live lock, drawing and empty selection are protected.\n");
        }
        finally
        {
            locked = false; drawing = false;
            outputSettings = savedOutput;
            for (int index = 0; index < saved.Length; index++)
            {
                saved[index].OutputRegion = placements[index].OutputRegion;
                saved[index].OutputPlacementInitialized = placements[index].OutputPlacementInitialized;
            }
            fields.Clear(); foreach (var field in saved) fields.Add(field);
            SyncFields(); FieldList.SelectedItem = selected; WorkspaceTabs.SelectedIndex = tab;
            dirty = wasDirty; SetupTitle.Text = title; PushPlan();
        }
    }
}
