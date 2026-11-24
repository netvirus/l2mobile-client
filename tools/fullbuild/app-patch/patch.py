import sys
d = 'D:/L2-MOBILE-CLIENT-GODCLIENT/app/scripts'
def rw(name, f):
    p = d + '/' + name
    t = open(p, encoding='utf-8-sig', newline='').read()
    nl = '\r\n' if '\r\n' in t else '\n'
    t2 = f(t.replace('\r\n', '\n')).replace('\n', nl)
    open(p, 'w', encoding='utf-8', newline='').write(t2)
def main(t):
    a = "    public override void _Ready()\n    {\n"
    assert t.count(a) == 1
    t = t.replace(a, a + """        // full build: the game files come inside the APK and are unpacked into the folder on the first start
        if (AssetUnpack.IfNeeded() is { } unpack)
        {
            unpack.Done += () => { unpack.QueueFree(); Start(); };
            AddChild(unpack);
            return;
        }
        Start();
    }

    private void Start()
    {
""")
    b = """            root.AddChild(bg);
        }
        string logoPath ="""
    assert t.count(b) == 1
    t = t.replace(b, """            root.AddChild(bg);
        }
        // the build's version (tools/build-full.ps1 writes it), bottom right: which build is on the phone
        if (ProjectSettings.GetSetting("application/config/version").AsString() is { Length: > 0 } version)
        {
            var label = new Label
            {
                Text = version, AnchorLeft = 1, AnchorRight = 1, AnchorTop = 1, AnchorBottom = 1,
                OffsetLeft = -300, OffsetRight = -8, OffsetTop = -26, OffsetBottom = -4,
                HorizontalAlignment = HorizontalAlignment.Right, Modulate = new Color(1, 1, 1, 0.6f),
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            label.AddThemeFontSizeOverride("font_size", 13);
            root.AddChild(label);
        }
        string logoPath =""")
    return t
def assets(t):
    a = '''    public static readonly string Root = OS.GetName() == "Android"
        ? "/storage/emulated/0/Android/data/org.l2mobile.client/files/assets"
        :'''
    assert t.count(a) == 1
    t = t.replace(a, '''    public static readonly string Root = OS.GetName() == "Android"
        ? AndroidRoot()
        :''')
    i = t.index('\n', t.index('"D:/L2-MOBILE-CLIENT/assets";')) + 1
    return t[:i] + '''
    /// <summary>The app's folder on the shared storage; the app's private storage if that one cannot be made.</summary>
    private static string AndroidRoot()
    {
        const string shared = "/storage/emulated/0/Android/data/org.l2mobile.client/files/assets";
        try
        {
            Directory.CreateDirectory(shared);
            string probe = shared + "/.probe";
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return shared;
        }
        catch (Exception e)
        {
            GD.PrintErr($"No access to {shared}: {e.Message}");
            return OS.GetUserDataDir() + "/assets";
        }
    }
''' + t[i:]
rw('Main.cs', main); rw('Assets.cs', assets)
print('ok')
