using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using GilLedger.Core;

namespace GilLedger.Automation;

/// <summary>Reading and clicking the game's windows (framework thread only).</summary>
public static unsafe class GameUi
{
    /// <summary>
    /// Fires a window's callback with values that may hold text (a search box's words): an int, a
    /// string, or null for an empty value. As <see cref="Fire(UiCall, IReadOnlyDictionary{string, long}?)"/> otherwise.
    /// </summary>
    public static bool FireValues(string name, bool close, params object?[] values)
    {
        var addon = Ready(name);
        if (addon == null) return false;
        var size = sizeof(AtkValue) * Math.Max(1, values.Length);
        var ptr = (AtkValue*)Marshal.AllocHGlobal(size);
        var texts = new List<IntPtr>();
        try
        {
            new Span<byte>(ptr, size).Clear();
            for (var i = 0; i < values.Length; i++)
            {
                switch (values[i])
                {
                    case int n:
                        ptr[i].Type = AtkValueType.Int;
                        ptr[i].Int = n;
                        break;
                    case string text:
                        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
                        var mem = Marshal.AllocHGlobal(bytes.Length + 1);
                        texts.Add(mem);
                        Marshal.Copy(bytes, 0, mem, bytes.Length);
                        ((byte*)mem)[bytes.Length] = 0;
                        ptr[i].Type = AtkValueType.String;
                        ptr[i].String = (byte*)mem;
                        break;
                    default:
                        ptr[i].Type = AtkValueType.Undefined;
                        break;
                }
            }
            addon->FireCallback((uint)values.Length, ptr, close);
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal((IntPtr)ptr);
            foreach (var t in texts) Marshal.FreeHGlobal(t);
        }
    }

    /// <summary>A window that's open, shown and finished loading, or null.</summary>
    public static AtkUnitBase* Ready(string name)
    {
        var a = Services.GameGui.GetAddonByName<AtkUnitBase>(name);
        return a != null && a->IsVisible && a->IsReady && a->IsFullyLoaded() ? a : null;
    }

    public static bool IsOpen(string name) => Ready(name) != null;

    /// <summary>The windows that have the game's focus (what you type or press goes to them), by name.</summary>
    public static List<string> Focused()
    {
        var list = new List<string>();
        var m = RaptureAtkUnitManager.Instance();
        if (m == null) return list;
        foreach (var entry in m->AtkUnitManager.FocusedUnitsList.Entries)
            if (entry.Value != null && entry.Value->IsVisible) list.Add(entry.Value->NameString);
        return list;
    }

    /// <summary>
    /// Fires a window's callback, which is what clicking in it does (ECommons' <c>Callback.Fire</c>
    /// does the same). Returns false (and does nothing) when the window isn't open.
    /// </summary>
    public static bool Fire(UiCall call, IReadOnlyDictionary<string, long>? blanks = null)
    {
        var addon = Ready(call.Addon);
        if (addon == null) return false;
        var values = call.Resolve(blanks);
        var size = sizeof(AtkValue) * Math.Max(1, values.Count);
        var ptr = (AtkValue*)Marshal.AllocHGlobal(size);
        try
        {
            new Span<byte>(ptr, size).Clear();
            for (var i = 0; i < values.Count; i++)
            {
                var (kind, value) = values[i];
                switch (kind)
                {
                    case ArgKind.UInt:
                        ptr[i].Type = FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.UInt;
                        ptr[i].UInt = (uint)value;
                        break;
                    case ArgKind.Empty:
                        ptr[i].Type = FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.Undefined;
                        break;
                    default:
                        ptr[i].Type = FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.Int;
                        ptr[i].Int = (int)value;
                        break;
                }
            }
            addon->FireCallback((uint)values.Count, ptr, call.Close);
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal((nint)ptr);
        }
    }

    /// <summary>The entries of the open context menu, as words (count in AtkValues[0], texts from AtkValues[8]) [ECommons].</summary>
    public static List<string>? MenuEntries()
    {
        var a = Ready(UiTable.ContextMenu);
        if (a == null || a->AtkValues == null || a->AtkValuesCount == 0) return null;
        var count = (int)a->AtkValues[0].UInt;
        var list = new List<string>();
        for (var i = 0; i < count && 8 + i < a->AtkValuesCount; i++)
        {
            var v = a->AtkValues[8 + i];
            list.Add(IsText(v.Type) && v.String.Value != null ? Text(v.String.Value) : string.Empty);
        }
        return list;
    }

    /// <summary>The yes/no box's question, or null when there isn't one.</summary>
    public static string? YesNoText()
    {
        var a = (AddonSelectYesno*)Ready(UiTable.YesNo);
        if (a == null) return null;
        if (a->AtkUnitBase.AtkValues != null && a->AtkUnitBase.AtkValuesCount > 0 && IsText(a->AtkUnitBase.AtkValues[0].Type) && a->AtkUnitBase.AtkValues[0].String.Value != null)
            return Text(a->AtkUnitBase.AtkValues[0].String.Value);
        return string.Empty;
    }

    /// <summary>
    /// Whether the yes/no box can be answered yes: true when its Yes can be pressed. When it waits for its checkbox ("Purchase
    /// despite being unable to equip."), <paramref name="tick"/> ticks it as the mouse does, and the Yes comes a moment later. [GatherBuddy Reborn]
    /// </summary>
    public static bool YesReady(bool tick)
    {
        var a = (AddonSelectYesno*)Ready(UiTable.YesNo);
        if (a == null || a->YesButton == null) return false;
        var box = a->ConfirmCheckBox;
        var owner = box == null ? null : box->OwnerNode;
        if (owner == null || !owner->AtkResNode.IsVisible() || box->IsChecked) return a->YesButton->IsEnabled;
        if (!tick || !box->IsEnabled) return false;
        var first = (AtkEvent*)owner->AtkResNode.AtkEventManager.Event;
        var e = first;
        while (e != null && e->State.EventType != AtkEventType.ButtonClick) e = e->NextEvent;
        if (e == null) e = first;
        if (e == null) return false;
        box->SetChecked(true);
        var data = new AtkEventData();
        a->AtkUnitBase.ReceiveEvent(e->State.EventType, (int)e->Param, e, &data);
        return false;
    }

    /// <summary>Closes a window the way its close button does, if it's open.</summary>
    public static void Close(string name)
    {
        var a = Ready(name);
        if (a != null) a->Close(true);
    }

    /// <summary>Clicks a window's button by its node, as the mouse does. False when it isn't there or can't be pressed.</summary>
    public static bool ClickButton(string name, uint node)
    {
        var a = Ready(name);
        if (a == null) return false;
        var button = a->GetComponentButtonById(node);
        if (button == null || !button->IsEnabled) return false;
        var owner = button->AtkComponentBase.OwnerNode;
        if (owner == null || !owner->AtkResNode.IsVisible()) return false;
        var e = (AtkEvent*)owner->AtkResNode.AtkEventManager.Event;
        if (e == null) return false;
        a->ReceiveEvent(e->State.EventType, (int)e->Param, e);
        return true;
    }

    /// <summary>Makes a window's drop-down list (by its node) show an entry. Nothing happens when it isn't there.</summary>
    public static void PickInList(string name, uint node, int index)
    {
        var a = Ready(name);
        if (a == null) return;
        for (var i = 0; i < a->UldManager.NodeListCount; i++)
        {
            var n = a->UldManager.NodeList[i];
            if (n == null || n->NodeId != node || (ushort)n->Type < 1000) continue;
            var c = n->GetAsAtkComponentNode();
            if (c == null || c->Component == null) continue;
            var list = c->GetAsAtkComponentDropdownList();
            if (list != null) list->SelectItem(index);
            return;
        }
    }

    /// <summary>A whole number among a window's values, or 0.</summary>
    public static uint Number(string name, int index)
    {
        var a = Ready(name);
        if (a == null || a->AtkValues == null || index < 0 || index >= a->AtkValuesCount) return 0;
        var v = a->AtkValues[index];
        return ((int)v.Type & 0xF) is 3 or 5 ? v.UInt : 0;
    }

    /// <summary>The id of the open bag window (the item menu opens "from" it), or 0.</summary>
    public static uint BagWindowId()
    {
        foreach (var name in UiTable.BagWindows)
        {
            var a = Ready(name);
            if (a != null) return a->Id;
        }
        return 0;
    }

    /// <summary>A window's text values by their index in its AtkValues.</summary>
    public static Dictionary<int, string> TextValues(string name)
    {
        var result = new Dictionary<int, string>();
        var a = Ready(name);
        if (a == null || a->AtkValues == null) return result;
        for (var i = 0; i < a->AtkValuesCount; i++)
        {
            var v = a->AtkValues[i];
            if (IsText(v.Type) && v.String.Value != null) result[i] = Text(v.String.Value);
        }
        return result;
    }

    /// <summary>The texts a window shows, as its nodes hold them (its values may not have them all), top to bottom.</summary>
    public static List<string> ShownTexts(string name)
    {
        var list = new List<string>();
        var a = Ready(name);
        if (a != null) AddShown(&a->UldManager, list, 0);
        return list;
    }

    private static void AddShown(AtkUldManager* m, List<string> list, int depth)
    {
        if (m->NodeList == null || depth > 6) return;
        for (var i = m->NodeListCount - 1; i >= 0; i--)
        {
            var n = m->NodeList[i];
            if (n == null || !n->IsVisible()) continue;
            if (n->Type == NodeType.Text)
            {
                var text = ((AtkTextNode*)n)->NodeText.StringPtr.Value;
                if (text != null) list.Add(Text(text));
            }
            else if ((ushort)n->Type >= 1000)
            {
                var c = ((AtkComponentNode*)n)->Component;
                if (c != null) AddShown(&c->UldManager, list, depth + 1);
            }
        }
    }

    /// <summary>
    /// A window's values in order, numbers and texts (anything else as neither), for readers that find
    /// rows by their shape (the sale history). Empty when the window isn't open.
    /// </summary>
    public static List<UiValue> Values(string name, int max = 4000)
    {
        var list = new List<UiValue>();
        var a = Ready(name);
        if (a == null || a->AtkValues == null) return list;
        var count = Math.Min((int)a->AtkValuesCount, max);
        for (var i = 0; i < count; i++)
        {
            var v = a->AtkValues[i];
            var t = (int)v.Type & 0xF;
            if (IsText(v.Type) && v.String.Value != null) list.Add(UiValue.Of(Text(v.String.Value)));
            else if (t == 3) list.Add(UiValue.Of(v.Int));
            else if (t == 5) list.Add(UiValue.Of(v.UInt));
            else if (t == 4) list.Add(UiValue.Of(v.Int64));
            else list.Add(new UiValue(null, null));
        }
        return list;
    }

    /// <summary>Every value a window holds, typed ("[12] i:3"), for diagnostics.</summary>
    public static string DumpValues(string name, int max = 2000)
    {
        var a = Ready(name);
        if (a == null) return $"{name}: not open";
        if (a->AtkValues == null) return $"{name}: no values";
        var count = Math.Min((int)a->AtkValuesCount, max);
        return $"{name} ({a->AtkValuesCount} values): " + string.Join(" ", Enumerable.Range(0, count).Select(i => $"[{i}] {Describe(&a->AtkValues[i], 1)}"));
    }

    public static bool IsText(FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType type) =>
        ((int)type & 0xF) is 8 or 0xA;

    public static string Text(byte* ptr)
    {
        try
        {
            // Lumina's span reader: no copy of the bytes and no payload objects (this runs for every
            // row of the furnishing list, every frame it's being read).
            return new Lumina.Text.ReadOnly.ReadOnlySeStringSpan(ptr).ExtractText().Trim();
        }
        catch
        {
            return Marshal.PtrToStringUTF8((nint)ptr) ?? string.Empty;
        }
    }

    /// <summary>A callback's values as text ("i:1, u:7, s:\"Place\""), for logs.</summary>
    public static string Describe(AtkValue* values, uint count)
    {
        var parts = new List<string>();
        for (var i = 0; i < count && i < 32; i++)
        {
            var v = values[i];
            var t = (int)v.Type & 0xF;
            parts.Add(t switch
            {
                0 => "empty",
                2 => $"b:{v.Byte != 0}",
                3 => $"i:{v.Int}",
                4 => $"i64:{v.Int64}",
                5 => $"u:{v.UInt}",
                7 => $"f:{v.Float}",
                _ when IsText(v.Type) && v.String.Value != null => $"s:\"{Text(v.String.Value)}\"",
                _ => $"type{(int)v.Type}",
            });
        }
        return string.Join(", ", parts);
    }
}
