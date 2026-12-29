using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MyLauncher.Presentation;

/// <summary>Звіряє прив'язки XAML із ViewModel-ами (сам WPF тут не потрібен).</summary>
static class XamlTests
{
    static string App()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "MyLauncher.App"))) dir = dir.Parent;
        return dir == null ? null : Path.Combine(dir.FullName, "src", "MyLauncher.App");
    }

    static readonly List<string> Problems = new List<string>();
    static int checkedCount;

    static Type Resolve(Type type, string path, string where)
    {
        foreach (var part in path.Split('.'))
        {
            var property = type.GetProperty(part);
            if (property == null) { Problems.Add(where + ": " + type.Name + " has no '" + part + "'"); return null; }
            type = property.PropertyType;
        }
        return type;
    }

    static bool Writable(Type type, string path)
    {
        var parts = path.Split('.');
        for (int i = 0; i < parts.Length - 1; i++) type = type.GetProperty(parts[i]).PropertyType;
        var setter = type.GetProperty(parts[parts.Length - 1]).GetSetMethod();
        return setter != null;
    }

    static Type ItemType(Type collection)
    {
        if (collection == null) return null;
        var args = collection.GetGenericArguments();
        return args.Length == 1 ? args[0] : null;
    }

    static void Walk(XElement e, Type context, string file)
    {
        var name = e.Name.LocalName;
        if (name == "DataTemplate")
        {
            var dataType = (string)e.Attribute("DataType");
            var key = e.Attributes().Where(a => a.Name.LocalName == "Key").Select(a => a.Value).FirstOrDefault();
            if (dataType != null) context = typeof(HomePage).Assembly.GetType("MyLauncher.Presentation." + Regex.Match(dataType, @"p:(\w+)").Groups[1].Value, true);
            else if (key == "ThemeCard") context = typeof(ThemeItem);
            else if (key == "FileList") context = typeof(FolderPage);
        }

        Type items = null;
        foreach (var attribute in e.Attributes())
        {
            var m = Regex.Match(attribute.Value, @"^\{Binding\s+(?!ElementName)([A-Za-z_][\w.]*)(.*)\}$");
            if (!m.Success || context == null) continue;
            var path = m.Groups[1].Value;
            var rest = m.Groups[2].Value;
            var where = file + " <" + name + " " + attribute.Name.LocalName + ">";
            var type = context;
            if (rest.Contains("AncestorType=Window") || rest.Contains("AncestorType=UserControl")) type = typeof(MainViewModel);
            else if (rest.Contains("AncestorType=ItemsControl")) type = (Type)e.Ancestors().SelectMany(a => a.Annotations<Type>()).First();
            else if (rest.Contains("RelativeSource")) continue;
            if (path.StartsWith("DataContext.")) path = path.Substring("DataContext.".Length);
            checkedCount++;
            var result = Resolve(type, path, where);
            if (result == null) continue;
            var property = attribute.Name.LocalName;
            bool twoWayByDefault = property == "Text" && name == "TextBox" || property == "IsChecked"
                || property == "Value" || property == "SelectedValue" || property == "SelectedItem" || property == "Yaw" || property == "IsOpen";
            if (twoWayByDefault && !rest.Contains("Mode=OneWay") && !Writable(type, path))
                Problems.Add(where + ": two-way binding to read-only '" + path + "'");
            if (property == "ItemsSource") items = ItemType(result);
        }
        if (items != null) e.AddAnnotation(context); // власник списку - для прив'язок AncestorType=ItemsControl

        foreach (var child in e.Elements())
        {
            var childName = child.Name.LocalName;
            var inItemTemplate = items != null && childName.EndsWith(".ItemTemplate");
            Walk(child, inItemTemplate ? items : context, file);
        }
    }

    public static void Run(Action<string, Action<string>> test)
    {
        test("xaml: bindings match view models", d =>
        {
            var app = App();
            if (app == null) { Console.WriteLine("(XAML sources not found, skipped)"); return; }
            Problems.Clear();
            Walk(XDocument.Load(Path.Combine(app, "UI", "Pages.xaml")).Root, null, "Pages");
            Walk(XDocument.Load(Path.Combine(app, "UI", "Shell.xaml")).Root, typeof(MainViewModel), "Shell");
            Walk(XDocument.Load(Path.Combine(app, "UI", "VersionPicker.xaml")).Root, typeof(HomePage), "VersionPicker");
            if (checkedCount < 100) Problems.Add("only " + checkedCount + " bindings checked");
            if (Problems.Count > 0) throw new Exception(string.Join("\n", Problems));
        });
        test("xaml: static resources and translations", d =>
        {
            var app = App();
            if (app == null) return;
            var xaml = Directory.GetFiles(app, "*.xaml", SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)).Select(File.ReadAllText).ToList();
            var keys = new HashSet<string>(xaml.SelectMany(t => Regex.Matches(t, "x:Key=\"(\\w+)\"").Cast<Match>().Select(m => m.Groups[1].Value)));
            var missing = xaml.SelectMany(t => Regex.Matches(t, @"\{StaticResource (\w+)\}").Cast<Match>().Select(m => m.Groups[1].Value))
                .Where(k => !keys.Contains(k)).Distinct().ToList();
            if (missing.Count > 0) throw new Exception("missing resources: " + string.Join(", ", missing));

            // пензлі теми лежать у ресурсах програми й перекривають стилі з тією самою назвою
            var brushes = Regex.Matches(File.ReadAllText(Path.Combine(app, "Themes", "Palette.cs")), "r\\[\"(\\w+)\"\\]")
                .Cast<Match>().Select(m => m.Groups[1].Value).ToList();
            var clashes = brushes.Where(keys.Contains).ToList();
            if (brushes.Count < 20 || clashes.Count > 0) throw new Exception("theme/style key clash: " + string.Join(", ", clashes));
            var unknown = xaml.SelectMany(t => Regex.Matches(t, @"\{DynamicResource (\w+)\}").Cast<Match>().Select(m => m.Groups[1].Value))
                .Where(k => !brushes.Contains(k) && !keys.Contains(k)).Distinct().ToList();
            if (unknown.Count > 0) throw new Exception("unknown dynamic resources: " + string.Join(", ", unknown));

            // кожен видимий рядок має переклад усіма мовами
            var texts = new HashSet<string>();
            foreach (var t in xaml)
                foreach (Match m in Regex.Matches(t, @"\{ui:T '((?:\\'|[^'])*)'\}")) texts.Add(m.Groups[1].Value.Replace("\\'", "'"));
            var sources = new[] { app, Path.Combine(app, "..", "MyLauncher.Presentation"), Path.Combine(app, "..", "MyLauncher.Core") }
                .SelectMany(f => Directory.GetFiles(f, "*.cs", SearchOption.AllDirectories))
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar));
            foreach (var file in sources)
                foreach (Match m in Regex.Matches(File.ReadAllText(file), "(?:I18n\\.T|new Choice\\(\"\\w+\", I18n\\.T)\\(\"((?:\\\\.|[^\"\\\\])*)\""))
                    texts.Add(m.Groups[1].Value.Replace("\\n", "\n").Replace("\\\"", "\""));
            var report = new List<string>();
            foreach (var code in new[] { "en", "ru", "it" })
            {
                var table = MyLauncher.Core.Json.ParseObject(File.ReadAllText(Path.Combine(app, "Locales", code + ".json")));
                report.AddRange(texts.Where(x => !table.ContainsKey(x)).Select(x => code + "\t" + x.Replace("\n", "\\n")));
            }
            if (report.Count > 0) throw new Exception(report.Count + " missing translations:\n" + string.Join("\n", report));
        });
    }
}
