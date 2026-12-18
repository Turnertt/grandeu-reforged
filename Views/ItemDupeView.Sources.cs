using System.Windows;
using System.Windows.Controls;

namespace Modinator.Views;

public partial class ItemDupeView
{
    private sealed record SourceSnapshot(ItemDupeValues Values, long[] References, string Name, string Description, string Forger, string DisplayName);
    private sealed record PreparedCopy(ItemDupeValues Values, string Name, string Description, string Forger,
        long[] References, long World, DupeReferenceResolver? Resolver);

    private SourceSnapshot ReadLiveSource(long world)
    {
        _sourceSession.Check();
        if (_sourceAddr is not long address || _sourceId is not ItemIdentity id)
            throw new InvalidOperationException("Pick a live source item first.");
        if (_remoteSource != null) MultiplayerEquipment.Verify(_remoteSource, world);
        if (Base.Instance.TargetIs64Bit)
        {
            var native64 = DupeMemory.ReadItem64(address);
            if (!id.Matches(native64)) throw new InvalidOperationException(ItemIdentity.ChangedMessage);
            var snap = new SourceSnapshot(
                ItemDupeValues.Capture(native64),
                References64(native64),
                Base.ReadItemString(address, "EquipmentName"),
                Base.ReadItemString(address, "Description"),
                Base.ReadItemString(address, "ForgerName"),
                DupeMemory.ItemName(address));
            _sourceSession.Check();
            if (!id.Matches(DupeMemory.ReadItem64(address))) throw new InvalidOperationException(ItemIdentity.ChangedMessage);
            return snap;
        }
        int addr32 = unchecked((int)address);
        var native = DupeMemory.ReadItem(addr32);
        if (!id.Matches(native)) throw new InvalidOperationException(ItemIdentity.ChangedMessage);
        var snapshot = new SourceSnapshot(
            ItemDupeValues.Capture(native),
            References(native),
            Base.ReadItemString(address, "EquipmentName"),
            Base.ReadItemString(address, "Description"),
            Base.ReadItemString(address, "ForgerName"),
            DupeMemory.ItemName(address));
        _sourceSession.Check();
        if (!id.Matches(DupeMemory.ReadItem(addr32))) throw new InvalidOperationException(ItemIdentity.ChangedMessage);
        return snapshot;
    }

    // Also called by MainWindow when the Templates tab's USE IN DUPE is pressed.
    internal void UseTemplate(ItemTemplate entry)
    {
        if (_busy) return;
        _templateSource = entry.Copy();
        _sourceAddr = null;
        _sourceId = null;
        _remoteSource = null;
        TxtSrcName.Text = entry.DisplayName;
        TxtSrcName.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        TxtSrcMeta.Text = "Template: " + entry.Name;
        TxtSrcAddr.Text = "Saved " + entry.CreatedUtc.ToLocalTime().ToString("g");
        var previewUser = Base.ItemToUser(entry.Values.Preview());
        SetCardIcon(false, ItemIconSpec.FromTemplate(entry), previewUser.EquipmentType);
        BuildStats(SrcStats, previewUser);
        SrcEmpty.Visibility = Visibility.Collapsed;
        SrcBody.Visibility = Visibility.Visible;
        RefreshDupeEnabled();
    }

    // Another player's equipped item or a floor drop, picked in the source
    // picker's Players & Floor tab. Re-verified against the live game before
    // every read (MultiplayerEquipment.Verify).
    private void UseRemote(MultiplayerItem item)
    {
        _remoteSource = item;
        _sourceAddr = item.Address;
        _sourceId = item.Identity;
        _sourceSession = item.Session;
        _templateSource = null;
        ShowItem(false, item.Address);
        TxtSrcAddr.Text = item.SourceDescription + " · live source";
        RefreshDupeEnabled();
    }

    private void BtnSaveTemplate_Click(object sender, RoutedEventArgs e) => AddToTemplates(target: false);
    private void BtnSaveTargetTemplate_Click(object sender, RoutedEventArgs e) => AddToTemplates(target: true);

    // "Add to templates" on the source or the target card. The picked item
    // stays picked; the saved template goes to the library (Templates tab).
    private async void AddToTemplates(bool target)
    {
        long? picked = target ? _sacrificialAddr : _sourceAddr;
        ItemIdentity? pickedId = target ? _sacrificialId : _sourceId;
        if (_busy || picked is not long address || pickedId is not ItemIdentity identity ||
            !Base.OpenProcess() || Window.GetWindow(this) is not MainWindow main) return;
        var session = target ? _targetSession : _sourceSession;
        var remote = target ? null : _remoteSource;
        BeginOperation(target ? "Reading target and saving its item references…" : "Reading source and saving its item references…");
        try
        {
            var token = _operation!.Token;
            var entry = await Task.Run(() => main.ReadForDupe(world =>
            {
                return ItemTemplateCapture.Capture(address, identity, session, token,
                    remote != null ? () => MultiplayerEquipment.Verify(remote, world) : null);
            }, discoverWorld: remote != null));
            token.ThrowIfCancellationRequested();
            EndOperation();
            var dialog = new ItemTemplateEditDialog(entry, isNew: true) { Owner = main };
            TxtStatus.Text = dialog.ShowDialog() == true && dialog.Saved is ItemTemplate saved
                ? "Template saved: " + saved.Name
                : "Template not saved.";
        }
        catch (OperationCanceledException) { EndOperation(); TxtStatus.Text = "Template capture cancelled."; }
        catch (Exception ex) { EndOperation(); TxtStatus.Text = "Template not saved: " + ex.Message; }
    }

    private static long[] References(ItemNative n) =>
        [(uint)n.EquipmentTemplate, (uint)n.DamageReductions[0].DamageType, (uint)n.DamageReductions[1].DamageType,
         (uint)n.DamageReductions[2].DamageType, (uint)n.DamageReductions[3].DamageType, (uint)n.WeaponAdditionalDamage.DamageType];

    private static long[] References64(ItemNative64 n) =>
        [n.EquipmentTemplate, n.DamageReductions[0].DamageType, n.DamageReductions[1].DamageType,
         n.DamageReductions[2].DamageType, n.DamageReductions[3].DamageType, n.WeaponAdditionalDamage.DamageType];

    private static void SetReferences(ref ItemNative merged, long[] references)
    {
        merged.EquipmentTemplate = unchecked((int)references[0]);
        for (int i = 0; i < 4; i++) merged.DamageReductions[i].DamageType = unchecked((int)references[i + 1]);
        merged.WeaponAdditionalDamage.DamageType = unchecked((int)references[5]);
    }

    private static void SetReferences64(ref ItemNative64 merged, long[] references)
    {
        merged.EquipmentTemplate = references[0];
        for (int i = 0; i < 4; i++) merged.DamageReductions[i].DamageType = references[i + 1];
        merged.WeaponAdditionalDamage.DamageType = references[5];
    }

    private ItemNative ReadOwnedTarget(MainWindow main, long address)
    {
        if (!LayoutRegistry.ItemBlockOk(out string why)) throw new InvalidOperationException(why);
        _targetSession.Check();
        int addr32 = unchecked((int)address);
        var target = DupeMemory.ReadItem(addr32);
        if (_sacrificialId is not ItemIdentity id || !id.Matches(target))
            throw new InvalidOperationException(ItemIdentity.ChangedMessage);
        int pawn = main.ResolvePlayerPawnAddress();
        if (main.LastPlayerPick < MainWindow.PlayerPawnPick.LocalPlayer)
            throw new InvalidOperationException("Your character could not be verified, so the target can't be confirmed as yours. Load into the Tavern or a level and try again.");
        int hm = GameChain.ResolveHeroManager(pawn);
        if (!GameChain.IsVerifiedHeroManager(hm)) throw new InvalidOperationException("Your local inventory is unavailable.");
        int equipment = unchecked(addr32 - 0x38);
        bool owned = GameChain.ReadItemBox(hm).Contains(equipment);
        if (!owned)
            foreach (int hero in GameChain.ReadLocalHeroes(hm))
            {
                var f = HeroFields.Of(hero);
                if (DupeMemory.ReadArray(hero + f.Equipments, 128).Contains(equipment) || GameChain.RdInt(hero + f.Weapon) == equipment)
                { owned = true; break; }
            }
        if (!owned) throw new InvalidOperationException("The target is no longer in your item box or on one of your heroes. Pick it again.");
        _targetSession.Check();
        var latest = DupeMemory.ReadItem(addr32);
        if (!id.Matches(latest)) throw new InvalidOperationException(ItemIdentity.ChangedMessage);
        return latest;
    }

    private ItemNative64 ReadOwnedTarget64(long address)
    {
        if (!LayoutRegistry.ItemBlockOk(out string why)) throw new InvalidOperationException(why);
        _targetSession.Check();
        var target = DupeMemory.ReadItem64(address);
        if (_sacrificialId is not ItemIdentity id || !id.Matches(target))
            throw new InvalidOperationException(ItemIdentity.ChangedMessage);
        long hm = GameChain.ResolveHeroManager64(0);
        if (hm == 0) throw new InvalidOperationException("Your local inventory is unavailable.");
        long equipment = address - DDLayout.X64.ItemNativeOffset;
        // ReadItemBox64 returns ItemNative64 addresses (obj + 0x58), while hero Equipments/Weapon store raw UHeroEquipment* pointers.
        bool owned = GameChain.ReadItemBox64(hm).Contains(address);
        if (!owned)
            foreach (long hero in GameChain.ReadLocalHeroes64(hm))
            {
                var f = HeroFields.Of64(hero);
                if (DupeMemory.ReadArray64(hero + f.Equipments, 128).Contains(equipment) || Base.Instance.ReadPtr(hero + f.Weapon) == equipment)
                { owned = true; break; }
            }
        if (!owned) throw new InvalidOperationException("The target is no longer in your item box or on one of your heroes. Pick it again.");
        _targetSession.Check();
        var latest = DupeMemory.ReadItem64(address);
        if (!id.Matches(latest)) throw new InvalidOperationException(ItemIdentity.ChangedMessage);
        return latest;
    }

    private async void BtnDupe_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _sacrificialAddr is not long targetAddress || (_sourceAddr == null && _templateSource == null) ||
            targetAddress == _sourceAddr || !Base.OpenProcess() || Window.GetWindow(this) is not MainWindow main) return;
        bool is64 = Base.Instance.TargetIs64Bit;
        string? unstable = CurrentSourceClassPath() is string sourcePath ? ClassMismatch(targetAddress, sourcePath) : null;
        bool acceptedMismatch = unstable != null;
        if (MessageBox.Show(main, $"Overwrite “{TxtSacName.Text}” using “{TxtSrcName.Text}”?\n\n" +
            (unstable != null ? unstable + "\n\n" : "") +
            "Copy stats, item type, supported appearance and text. The target keeps its own identity.\n\n" +
            "This replaces the target item's values. The copy keeps the sacrificial item's old skin/look until you drop it. " +
            "Drop it and pick it back up to refresh the skin/texture.",
            "Confirm copy", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        BeginOperation("Preparing copy…");
        bool writeStarted = false;
        var notes = new List<string>();
        try
        {
            var token = _operation!.Token;
            var progress = new Progress<string>(text => { if (_busy) TxtStatus.Text = text; });
            var copy = await Task.Run(() => main.ReadForDupe(world =>
            {
                token.ThrowIfCancellationRequested();
                long[] targetRefs = is64
                    ? References64(ReadOwnedTarget64(targetAddress))
                    : References(ReadOwnedTarget(main, targetAddress));
                ItemDupeValues values;
                string name, description, forger;
                long[] references;
                DupeReferenceResolver? resolver = null;
                if (_templateSource is ItemTemplate entry)
                {
                    entry.Validate();
                    values = entry.Values;
                    name = entry.EquipmentName; description = entry.Description; forger = entry.ForgerName;
                    resolver = new DupeReferenceResolver(token);
                    references = resolver.Resolve(entry.References, progress, targetRefs);
                }
                else
                {
                    var source = ReadLiveSource(world);
                    values = source.Values;
                    name = source.Name; description = source.Description; forger = source.Forger;
                    references = source.References;
                }
                token.ThrowIfCancellationRequested();
                if (is64) ReadOwnedTarget64(targetAddress);
                else ReadOwnedTarget(main, targetAddress);
                string sourceClass = _templateSource is ItemTemplate te
                    ? DupeMemory.TemplateClassPath(te.References[0])
                    : (is64 ? DupeMemory.ClassPath64(references[0]) : DupeMemory.ClassPath(unchecked((int)references[0])));
                if (!acceptedMismatch && ClassMismatch(targetAddress, sourceClass) is string why)
                    throw new InvalidOperationException(why + " Press Overwrite again to continue anyway.");
                if (_remoteSource != null) MultiplayerEquipment.Verify(_remoteSource, world);
                if (_sourceAddr != null) ReadLiveSource(world);
                if (resolver != null)
                    for (int i = 0; i < references!.Length; i++)
                        if (resolver.Key(references[i]) != _templateSource!.References[i])
                            throw new InvalidOperationException("A template reference unloaded. Retry the copy.");
                return new PreparedCopy(values, name, description, forger, references, world, resolver);
            }, discoverWorld: true));

            token.ThrowIfCancellationRequested();
            SaveBackup.OnGameWrite();
            _targetSession.Check();
            if (_sourceAddr != null)
            {
                var source = ReadLiveSource(copy.World);
                copy = new(source.Values, source.Name, source.Description, source.Forger,
                    source.References, copy.World, null);
            }
            if (copy.Resolver != null)
                for (int i = 0; i < copy.References!.Length; i++)
                    if (copy.Resolver.Key(copy.References[i]) != _templateSource!.References[i])
                        throw new InvalidOperationException("A template reference unloaded. Retry the copy.");

            string srcCls = is64 ? DupeMemory.ClassPath64(copy.References[0]) : DupeMemory.ClassPath(unchecked((int)copy.References[0]));
            if (!acceptedMismatch && ClassMismatch(targetAddress, srcCls) is string mismatch)
                throw new InvalidOperationException(mismatch + " Press Overwrite again to continue anyway.");
            if (acceptedMismatch) notes.Add("target was a different kind of item than the source");

            if (_sacrificialId is not ItemIdentity targetId)
                throw new InvalidOperationException(ItemIdentity.ChangedMessage);

            if (is64)
            {
                var target64 = ReadOwnedTarget64(targetAddress);
                if (!targetId.Matches(target64)) throw new InvalidOperationException(ItemIdentity.ChangedMessage);
                var merged64 = copy.Values.Apply(target64, DupeMemory.InstanceStateMask64(targetAddress - DDLayout.X64.ItemNativeOffset));
                SetReferences64(ref merged64, copy.References);
                token.ThrowIfCancellationRequested();
                _targetSession.Check();
                writeStarted = true;

                string customName = string.IsNullOrWhiteSpace(copy.Name) ? " " : copy.Name.Trim();
                merged64.EquipmentName = WriteFit64(target64.EquipmentName, customName, "Custom name", notes, allowTruncate: false);
                string description = copy.Description ?? "";
                string marked = Watermark.Apply(description);
                string compact = Watermark.ApplyCompact(description);
                int room = GameChain.IsGamePtr64(target64.Description.Address) ? target64.Description.MaximumLength : 0;
                // 64-bit DD1 uses tbbmalloc.dll, which crashes (0xC0000005 in scalable_free)
                // when freeing a VirtualAllocEx page. Always stay inside the target's own buffer.
                if (marked.Length + 1 <= room || !Watermark.Enabled)
                    merged64.Description = WriteFit64(target64.Description, marked, "Description", notes, allowTruncate: true);
                else if (compact != description && compact.Length + 1 <= room)
                    merged64.Description = WriteFit64(target64.Description, compact, "Description", notes, allowTruncate: false);
                else
                    merged64.Description = WriteFit64(target64.Description, description, "Description", notes, allowTruncate: true);
                merged64.ForgerName = WriteFit64(target64.ForgerName, copy.Forger, "Forger name", notes, allowTruncate: false);

                Base.Instance.WriteMemory(targetAddress, Base.Push(merged64));
                _targetSession.Check();
                var actual64 = DupeMemory.ReadItem64(targetAddress);
                bool stillTarget64 = targetId.HasIds ? targetId.Matches(actual64) : actual64.EquipmentTemplate == merged64.EquipmentTemplate;
                if (!stillTarget64)
                    throw new InvalidOperationException("The target changed during the copy. Rescan before doing anything else.");
            }
            else
            {
                var target = ReadOwnedTarget(main, targetAddress);
                if (!targetId.Matches(target)) throw new InvalidOperationException(ItemIdentity.ChangedMessage);
                int addr32 = unchecked((int)targetAddress);
                var merged = copy.Values.Apply(target, DupeMemory.InstanceStateMask(unchecked(addr32 - 0x38)));
                SetReferences(ref merged, copy.References);
                token.ThrowIfCancellationRequested();
                _targetSession.Check();
                writeStarted = true;

                string customName = string.IsNullOrWhiteSpace(copy.Name) ? " " : copy.Name.Trim();
                merged.EquipmentName = WriteFit(target.EquipmentName, customName, "Custom name", notes, allowTruncate: false);
                string description = copy.Description ?? "";
                string marked = Watermark.Apply(description);
                string compact = Watermark.ApplyCompact(description);
                int room = GameChain.IsGamePtr(target.Description.Address) ? target.Description.MaximumLength : 0;
                if (marked.Length + 1 <= room || !Watermark.Enabled)
                    merged.Description = WriteFit(target.Description, marked, "Description", notes, allowTruncate: true);
                else if (compact != description && compact.Length + 1 <= room)
                    merged.Description = WriteFit(target.Description, compact, "Description", notes, allowTruncate: false);
                else
                    merged.Description = Base.WriteUni(addr32, "Description", marked);
                merged.ForgerName = WriteFit(target.ForgerName, copy.Forger, "Forger name", notes, allowTruncate: false);
                Base.Instance.WriteMemory(targetAddress, Base.Push(merged));
                _targetSession.Check();
                var actual = DupeMemory.ReadItem(addr32);
                bool stillTarget = targetId.HasIds ? targetId.Matches(actual) : actual.EquipmentTemplate == merged.EquipmentTemplate;
                if (!stillTarget)
                    throw new InvalidOperationException("The target changed during the copy. Rescan before doing anything else.");
            }

            EndOperation();
            ShowItem(true, targetAddress);
            TxtStatus.Text = "Copied. Drop the target and pick it back up to refresh its skin/texture, then rescan the Forge Viewer." +
                             (notes.Count > 0 ? " Note: " + string.Join("; ", notes) + "." : "");
            Base.LogEvent($"Item Dupe: copied onto {Base.AddressToString(targetAddress)}" + (notes.Count > 0 ? " — " + string.Join("; ", notes) : ""));
            Toast.Show("Drop the target and pick it back up to refresh its look, then rescan the Forge Viewer." +
                       (notes.Count > 0 ? "\n" + string.Join("; ", notes) + "." : ""), ToastKind.Success, "Item copied");
        }
        catch (OperationCanceledException) { EndOperation(); TxtStatus.Text = "Copy cancelled before writing."; }
        catch (Exception ex)
        {
            EndOperation();
            TxtStatus.Text = (writeStarted ? "Copy interrupted; some values may have changed. " : "Not copied. ") + ex.Message;
            Base.LogEvent("Item Dupe: " + TxtStatus.Text);
            Toast.Show(TxtStatus.Text, ToastKind.Error, "Item Dupe");
        }
    }

    private void BeginOperation(string status)
    {
        _operation = new CancellationTokenSource();
        _busy = true;
        RefreshDupeEnabled();
        TxtStatus.Text = status;
    }

    private void EndOperation()
    {
        _operation?.Dispose(); _operation = null;
        _busy = false;
        RefreshDupeEnabled();
    }

    private void BtnCancelOperation_Click(object sender, RoutedEventArgs e) => _operation?.Cancel();
}
