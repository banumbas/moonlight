using System.Linq;
using Content.Shared._Moonlight.Vendors;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;
using static System.StringComparison;
using static Robust.Client.UserInterface.Controls.LineEdit;

namespace Content.Client._Moonlight.Vendors;

public sealed partial class MoonlightAutomatedVendorBui : BoundUserInterface
{
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IPrototypeManager _prototype = default!;
    [Dependency] private IResourceCache _resource = default!;

    private MoonlightAutomatedVendorWindow? _window;

    public MoonlightAutomatedVendorBui(EntityUid owner, Enum uiKey) : base(owner, uiKey)
    {
    }

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<MoonlightAutomatedVendorWindow>();
        _window.Title = EntMan.GetComponentOrNull<MetaDataComponent>(Owner)?.EntityName ?? Loc.GetString("moonlight-vendor-title");

        if (EntMan.TryGetComponent(Owner, out MoonlightAutomatedVendorComponent? vendor))
            RebuildSections(vendor);

        _window.Search.OnTextChanged += OnSearchChanged;
        Refresh();
    }

    private void RebuildSections(MoonlightAutomatedVendorComponent vendor)
    {
        if (_window == null)
            return;

        _window.Sections.DisposeAllChildren();

        for (var sectionIndex = 0; sectionIndex < vendor.Sections.Count; sectionIndex++)
        {
            var section = vendor.Sections[sectionIndex];
            var uiSection = new MoonlightAutomatedVendorSection();
            uiSection.Label.SetMessage(GetSectionName(section));

            for (var entryIndex = 0; entryIndex < section.Entries.Count; entryIndex++)
            {
                var entry = section.Entries[entryIndex];
                var uiEntry = new MoonlightAutomatedVendorEntry();

                if (_prototype.TryIndex(entry.Id, out var entity))
                {
                    if (entry.Icon != null)
                    {
                        var spriteSys = EntMan.System<SpriteSystem>();
                        uiEntry.SetIcon(new List<Texture> { spriteSys.Frame0(entry.Icon) });
                    }
                    else
                    {
                        var displayId = entry.DisplayEntity ?? entry.Id;
                        if (_prototype.TryIndex(displayId, out var iconEntity))
                        {
                            var textures = SpriteComponent.GetPrototypeTextures(iconEntity, _resource)
                                .Select(o => o.Default)
                                .ToList();
                            Color? color = null;
                            if (iconEntity.TryGetComponent<SpriteComponent>("Sprite", out var entitySprites))
                                color = entitySprites.AllLayers.FirstOrDefault()?.Color;

                            uiEntry.SetIcon(textures, color);
                        }
                    }

                    var entryName = entry.Name != null ? Loc.GetString(entry.Name) : null;
                    uiEntry.ItemName = entryName?.Replace("\\n", "\n") ?? entity.Name;
                    uiEntry.Panel.Button.TitleLabel.SetMessage(entry.Recommended ? $"{uiEntry.ItemName}\u00A0★" : uiEntry.ItemName);

                    if (entry.Recommended)
                    {
                        uiEntry.Panel.Color = Color.FromHex("#102919");
                        uiEntry.Panel.BorderColor = Color.FromHex("#3A9B52");
                        uiEntry.Panel.HoveredColor = Color.FromHex("#3A9B52");
                    }

                    var entryDescription = entry.Description != null ? Loc.GetString(entry.Description) : entity.Description;
                    uiEntry.TooltipLabel.ToolTip = entryDescription;
                    uiEntry.TooltipLabel.TooltipDelay = 0;

                    var sectionI = sectionIndex;
                    var entryI = entryIndex;
                    uiEntry.Panel.Button.OnPressed += _ => SendMessage(new MoonlightVendorVendBuiMsg(sectionI, entryI));
                }

                uiSection.Entries.AddChild(uiEntry);
            }

            _window.Sections.AddChild(uiSection);
        }
    }

    private void OnSearchChanged(LineEditEventArgs args)
    {
        ApplySearchFilter(args.Text);
    }

    private void ApplySearchFilter(string? text)
    {
        if (_window == null)
            return;

        foreach (var sectionControl in _window.Sections.Children)
        {
            if (sectionControl is not MoonlightAutomatedVendorSection section)
                continue;

            var any = false;
            foreach (var entriesControl in section.Entries.Children)
            {
                if (entriesControl is not MoonlightAutomatedVendorEntry entry)
                    continue;

                if (string.IsNullOrWhiteSpace(text))
                    entry.Visible = true;
                else
                    entry.Visible = entry.ItemName.Contains(text, OrdinalIgnoreCase);

                if (entry.Visible)
                    any = true;
            }

            section.Visible = any;
        }
    }

    public void Refresh()
    {
        if (_window == null || _player.LocalEntity is not { } user ||
            !EntMan.TryGetComponent(Owner, out MoonlightAutomatedVendorComponent? vendor))
            return;

        _window.ReturnHint.Visible = vendor.AcceptReturns;
        _window.ReturnHint.Text = vendor.AcceptReturns ? Loc.GetString("moonlight-vendor-return-hint") : string.Empty;

        var vendorSystem = EntMan.System<MoonlightAutomatedVendorSystem>();
        var anyEntryWithPoints = false;

        for (var sectionIndex = 0; sectionIndex < vendor.Sections.Count; sectionIndex++)
        {
            var section = vendor.Sections[sectionIndex];

            if (sectionIndex >= _window.Sections.ChildCount)
                continue;

            var uiSection = (MoonlightAutomatedVendorSection)_window.Sections.GetChild(sectionIndex);

            for (var entryIndex = 0; entryIndex < section.Entries.Count; entryIndex++)
            {
                var entry = section.Entries[entryIndex];

                if (entryIndex >= uiSection.Entries.ChildCount)
                    continue;

                var uiEntry = (MoonlightAutomatedVendorEntry)uiSection.Entries.GetChild(entryIndex);
                var disabled = !vendorSystem.CanVend(vendor, section, entry, user);
                anyEntryWithPoints |= entry.Points is > 0;
                uiEntry.Amount.SetMessage(GetEntryStatus(section, entry));

                uiEntry.Amount.Modulate = disabled ? Color.Red : Color.White;
                uiEntry.Panel.Button.Disabled = disabled;
            }
        }

        _window.PointsLabel.Text = anyEntryWithPoints
            ? Loc.GetString("moonlight-vendor-points-remaining", ("points", vendorSystem.GetPoints(vendor, user)))
            : string.Empty;
    }

    private static string GetEntryStatus(MoonlightVendorSection section, MoonlightVendorEntry entry)
    {
        if (section.SharedChoice && section.IssuedChoice == entry.Id)
            return Loc.GetString("moonlight-vendor-issued");

        if (entry.Points is > 0)
            return Loc.GetString("moonlight-vendor-price", ("points", entry.Points.Value));

        return (entry.Stock ?? entry.Amount)?.ToString() ?? string.Empty;
    }

    private static FormattedMessage GetSectionName(MoonlightVendorSection section)
    {
        var label = Loc.TryGetString(section.Name, out var localized) ? localized : section.Name;
        var name = new FormattedMessage();
        name.PushTag(new MarkupNode("bold", new MarkupParameter(label.ToUpperInvariant()), null));
        name.AddText(label.ToUpperInvariant());

        if (section.SharedChoice)
            name.AddText($" ({Loc.GetString("moonlight-vendor-shared-choice")})");
        else if (section.TakeAll != null)
            name.AddText($" ({Loc.GetString("moonlight-vendor-take-all")})");
        else if (section.TakeOne != null)
            name.AddText($" ({Loc.GetString("moonlight-vendor-take-one")})");

        name.Pop();
        return name;
    }
}
