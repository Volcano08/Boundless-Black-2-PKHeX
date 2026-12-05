using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using PKHeX.Core;

namespace PKHeX.WinForms;

/// <summary>
/// The Pokémon World Tournament win counters of a Black 2 / White 2 save. The game opens its tournaments from them:
/// the Champions Tournament from the World Leaders wins, the World Leaders from the wins of the five regions, and so on.
/// The second reception desk, which offers most of them, also waits for the "Entered Hall of Fame" event flag.
/// </summary>
public sealed class SAV_PWT5 : Form
{
    private readonly SAV5B2W2 Origin;
    private readonly SAV5B2W2 SAV;
    private readonly PWTBlock5 PWT;

    private readonly NumericUpDown[] Counters = new NumericUpDown[PWTBlock5.RecordCount];
    private readonly NumericUpDown[] ExtraCounters = new NumericUpDown[PWTBlock5.ExtraTournamentCount];
    private readonly Label L_Status = new() { AutoSize = true, Margin = new Padding(12, 8, 12, 4) };
    private readonly CheckBox CHK_HallOfFame = new() { AutoSize = true, Margin = new Padding(12, 4, 12, 4), Text = "Entered Hall of Fame (event flag 2400)" };
    private bool Loading;

    public SAV_PWT5(SAV5B2W2 sav)
    {
        SAV = (SAV5B2W2)(Origin = sav).Clone();
        PWT = SAV.PWT;
        InitializeLayout();
        LoadValues();
    }

    private void InitializeLayout()
    {
        SuspendLayout();

        var tournaments = CreateTable();
        var row = 0;
        for (var id = PWTRecordID.Champion; id <= PWTRecordID.MixMaster; id++)
            AddCounter(tournaments, id, PWTBlock5.GetRecordName(id), row++);

        var types = CreateTable();
        row = 0;
        for (var id = PWTRecordID.Normal; id <= PWTRecordID.Dark; id++)
            AddCounter(types, id, id.ToString(), row++);

        var groups = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = Padding.Empty,
        };
        groups.Controls.Add(CreateGroup("Tournament wins", tournaments));
        groups.Controls.Add(CreateGroup("Type Expert wins", types));
        if (PWT.Exists(PWTTournament.KalosLeaders))
        {
            var extras = CreateTable();
            row = 0;
            foreach (var extra in Enum.GetValues<PWTTournament>().Where(PWTBlock5.IsExtraTournament))
                AddExtraCounter(extras, extra, row++);
            groups.Controls.Add(CreateGroup("Boundless Black 2 wins", extras));
        }

        var hint = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(520, 0),
            Margin = new Padding(12, 4, 12, 8),
            Text = "The first desk (Driftveil, Download, Rental, Mix) needs only wins. The second desk, which offers the Champions, " +
                   "Type Expert, Leaders, Rental Master and Mix Master tournaments, stays closed until Entered Hall of Fame is ticked. " +
                   "Unlock all tournaments sets the smallest counters that open every tournament. " +
                   "The Kalos to Professors wins are only listed on the records screen and counted in its total. No tournament waits for them.",
        };
        CHK_HallOfFame.CheckedChanged += (_, _) => UpdateStatus();

        var unlockChampions = new Button { Text = "Unlock Champions Tournament", AutoSize = true, Margin = new Padding(12, 3, 3, 3) };
        unlockChampions.Click += (_, _) => Unlock(champions: true);
        var unlockAll = new Button { Text = "Unlock all tournaments", AutoSize = true };
        unlockAll.Click += (_, _) => Unlock(champions: false);
        var save = new Button { Text = "Save", AutoSize = true, Margin = new Padding(36, 3, 3, 3) };
        save.Click += B_Save_Click;
        var cancel = new Button { Text = "Cancel", AutoSize = true };
        cancel.Click += (_, _) => Close();

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, 8),
        };
        buttons.Controls.Add(unlockChampions);
        buttons.Controls.Add(unlockAll);
        buttons.Controls.Add(save);
        buttons.Controls.Add(cancel);

        var root = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Dock = DockStyle.Fill,
        };
        root.Controls.Add(groups);
        root.Controls.Add(L_Status);
        root.Controls.Add(CHK_HallOfFame);
        root.Controls.Add(hint);
        root.Controls.Add(buttons);

        AcceptButton = save;
        AutoScaleDimensions = new SizeF(7F, 17F);
        AutoScaleMode = AutoScaleMode.Font;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        CancelButton = cancel;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Icon = Properties.Resources.Icon;
        MaximizeBox = false;
        MinimizeBox = false;
        Name = "SAV_PWT5";
        StartPosition = FormStartPosition.CenterParent;
        Text = "Pokémon World Tournament";
        Controls.Add(root);

        ResumeLayout(false);
        PerformLayout();
    }

    private static TableLayoutPanel CreateTable() => new()
    {
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        ColumnCount = 2,
        Dock = DockStyle.Fill,
    };

    private static GroupBox CreateGroup(string title, Control content)
    {
        var group = new GroupBox
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(8),
            Padding = new Padding(6),
            Text = title,
        };
        group.Controls.Add(content);
        return group;
    }

    private void AddCounter(TableLayoutPanel table, PWTRecordID id, string name, int row)
    {
        var label = new Label
        {
            Anchor = AnchorStyles.Left,
            AutoSize = true,
            Margin = new Padding(3, 5, 12, 5),
            Text = name,
        };
        var box = new NumericUpDown
        {
            Margin = new Padding(3, 2, 3, 2),
            Maximum = PWTBlock5.MaxRecord,
            Minimum = 0,
            TextAlign = HorizontalAlignment.Right,
            Width = 70,
        };
        box.ValueChanged += (_, _) => UpdateStatus();
        table.Controls.Add(label, 0, row);
        table.Controls.Add(box, 1, row);
        Counters[(int)id] = box;
    }

    /// <summary>The extra tournament that the <paramref name="index"/>th box belongs to (Kalos Leaders first).</summary>
    private static PWTTournament ExtraAt(int index) => (PWTTournament)((int)PWTTournament.KalosLeaders + index);

    private void AddExtraCounter(TableLayoutPanel table, PWTTournament tournament, int row)
    {
        var label = new Label
        {
            Anchor = AnchorStyles.Left,
            AutoSize = true,
            Margin = new Padding(3, 5, 12, 5),
            Text = PWTBlock5.GetTournamentName(tournament),
        };
        var box = new NumericUpDown
        {
            Enabled = PWT.HasExtraWins,
            Margin = new Padding(3, 2, 3, 2),
            Maximum = PWTBlock5.MaxRecord,
            Minimum = 0,
            TextAlign = HorizontalAlignment.Right,
            Width = 70,
        };
        table.Controls.Add(label, 0, row);
        table.Controls.Add(box, 1, row);
        ExtraCounters[tournament - PWTTournament.KalosLeaders] = box;
    }

    private void LoadValues()
    {
        Loading = true;
        for (int i = 0; i < PWTBlock5.RecordCount; i++)
            Counters[i].Value = Math.Min(PWT.GetPWTRecord(i), PWTBlock5.MaxRecord);
        for (int i = 0; i < ExtraCounters.Length; i++)
        {
            if (ExtraCounters[i] is { } extra)
                extra.Value = Math.Min(PWT.GetExtraWins(ExtraAt(i)), PWTBlock5.MaxRecord);
        }
        CHK_HallOfFame.Checked = PWT.HallOfFameEntered;
        Loading = false;
        UpdateStatus();
    }

    private void ReadValues()
    {
        for (int i = 0; i < PWTBlock5.RecordCount; i++)
            PWT.SetPWTRecord(i, (ushort)Counters[i].Value);
        if (PWT.HasExtraWins)
        {
            for (int i = 0; i < ExtraCounters.Length; i++)
                PWT.SetExtraWins(ExtraAt(i), (ushort)ExtraCounters[i].Value);
        }
        PWT.HallOfFameEntered = CHK_HallOfFame.Checked;
    }

    private void UpdateStatus()
    {
        if (Loading)
            return;
        int needed = PWT.ChampionsWinsRequired;
        var world = (int)Counters[(int)PWTRecordID.World].Value;
        if (world < needed)
            L_Status.Text = $"Champions Tournament: locked. It opens after {needed} World Leaders win{(needed == 1 ? string.Empty : "s")}.";
        else if (!CHK_HallOfFame.Checked)
            L_Status.Text = "Champions Tournament: enough wins, but its desk stays closed until Entered Hall of Fame is ticked.";
        else
            L_Status.Text = "Champions Tournament: open.";
    }

    private void Unlock(bool champions)
    {
        ReadValues();
        if (champions)
            PWT.UnlockChampionsTournament();
        else
            PWT.UnlockAllTournaments();
        if (!PWT.HallOfFameEntered && WinFormsUtil.Prompt(MessageBoxButtons.YesNo,
                "The desk that offers these tournaments stays closed until the Entered Hall of Fame flag (2400) is set.",
                "Set the flag too?") == DialogResult.Yes)
        {
            PWT.HallOfFameEntered = true;
        }
        LoadValues();
        WinFormsUtil.Asterisk();
    }

    private void B_Save_Click(object? sender, EventArgs e)
    {
        ReadValues();
        Origin.CopyChangesFrom(SAV);
        Close();
    }
}
