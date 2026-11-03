namespace squad_dma.Menu
{
    // The menu is described as data. A widget never owns a value: it reads and writes through the delegates, so the
    // same record works for a config property, a legacy control or a computed value.
    public abstract record Widget;
    public record Header(string Label) : Widget;
    public record Check(string Label, Func<bool> Get, Action<bool> Set, Func<bool> Enabled = null) : Widget;
    public record Slider(string Label, float Min, float Max, Func<float> Get, Action<float> Set, string Fmt, bool IsInt = true, Func<int, string> Text = null) : Widget;
    public record ColorRow(string Label, Func<(byte R, byte G, byte B)> Get, Action<byte, byte, byte> Set) : Widget;
    public record Separator() : Widget;
    /// <summary>A titled group. A click on its title folds it; <see cref="Collapsed"/> is the state (and the starting state).</summary>
    public record Section(string Label, Widget[] Children) : Widget { public bool Collapsed { get; set; } }
    public record ButtonRow(string[] Labels, Action[] Actions, Func<bool> Enabled = null) : Widget;
    public record Combo(string Label, Func<IReadOnlyList<string>> Items, Func<int> Get, Action<int> Set) : Widget;
    public record KeyBind(string Label, Func<string> Text, Action Capture, Func<string> Status = null) : Widget;
    public record Info(Func<string> Text) : Widget;
    /// <summary>A switch row under the tabs picks one of several pages; the page shown is remembered here.</summary>
    public record Pages(string[] Labels, Widget[][] Content) : Widget { public int Selected; }
    public record Tab(string Label, Widget[] Widgets);
    public record WindowDef(string Id, string Title, bool Arrow, int W, int H, int StartTab, Tab[] Tabs, Widget[] Widgets);
}
