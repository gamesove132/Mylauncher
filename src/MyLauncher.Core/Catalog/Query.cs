using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MyLauncher.Catalog
{
    public class Category
    {
        public string Key, Title, Keyword;
        /// <summary>Категорія Modrinth або null, якщо там такої немає (тоді пошук за ключовим словом).</summary>
        public string Facet;
        public Category(string key, string title, string facet, string keyword) { Key = key; Title = title; Facet = facet; Keyword = keyword; }
    }

    public static class Categories
    {
        public static readonly Category[] Mods =
        {
            new Category("furniture", "Меблі", null, "furniture"), new Category("vehicles", "Машини", "transportation", "vehicle"),
            new Category("weapons", "Зброя", null, "weapon"), new Category("ores", "Руди", null, "ore"),
            new Category("animals", "Тварини", null, "animals"), new Category("mobs", "Моби", "mobs", "mobs"),
            new Category("bosses", "Боси", null, "boss"), new Category("magic", "Магія", "magic", "magic"),
            new Category("tech", "Технології", "technology", "technology"), new Category("building", "Будівництво", null, "building"),
            new Category("food", "Їжа", "food", "food"), new Category("farming", "Фермерство", null, "farming"),
            new Category("dimensions", "Нові виміри", null, "dimension"), new Category("adventure", "Пригоди", "adventure", "adventure"),
            new Category("decoration", "Декорації", "decoration", "decoration"), new Category("optimization", "Оптимізація", "optimization", "optimization"),
            new Category("interface", "Інтерфейс", null, "hud"), new Category("other", "Інше", "utility", "utility"),
        };

        public static readonly Category[] Packs =
        {
            new Category("realistic", "Реалістичні", "realistic", "realistic"), new Category("simplistic", "Прості", "simplistic", "simple"),
            new Category("themed", "Тематичні", "themed", "themed"), new Category("vanilla", "У стилі гри", "vanilla-like", "vanilla"),
            new Category("blocks", "Блоки", "blocks", "blocks"), new Category("items", "Предмети", "items", "items"),
            new Category("entities", "Істоти", "entities", "mobs"), new Category("gui", "Інтерфейс", "gui", "gui"),
            new Category("16x", "16x", "16x", "16x"), new Category("32x", "32x", "32x", "32x"),
        };

        public static Category Find(IEnumerable<Category> list, string key) { return list.FirstOrDefault(c => c.Key == key); }
    }

    public class SearchQuery
    {
        /// <summary>Англійські слова для запитів; порожньо - показати популярне.</summary>
        public readonly List<string> Terms = new List<string>();
        public string Category = "";
        /// <summary>Українські слова, яких немає у словнику.</summary>
        public readonly List<string> Unknown = new List<string>();
    }

    /// <summary>Переклад звичайного українського запиту в англійські слова за основами слів (без мережі та ШІ).</summary>
    public static class UkrainianQuery
    {
        // основи слів через кому | англійські терміни | категорія
        static readonly string[] Table =
        {
            "мебл,стіл,стол,стіль,крісл,диван,шаф|furniture|furniture",
            "машин,авто,транспорт|car,vehicle|vehicles", "літак,вертол,авіа|plane,aircraft|vehicles", "поїзд,потяг,поїзд,залізниц|train|vehicles",
            "корабл,корабел,човн,човен|ship,boat|vehicles", "мотоцикл|motorcycle|vehicles", "космос,космі,ракет,планет|space,rocket|dimensions",
            "зброя,зброю,зброї,зброєю,пістолет,гвинтів,рушниц|gun,weapon|weapons", "меч|sword,weapon|weapons", "лук,стріл|bow|weapons",
            "брон,обладунк|armor|weapons", "інструмент,кирк,сокир|tools|other",
            "руд,мінерал,копал|ore|ores", "метал|metals,ore|ores",
            "тварин,звір,фаун|animals|animals", "динозавр|dinosaur|animals", "дракон|dragon|mobs", "риб|fish|animals", "пташ,птах|bird|animals",
            "моб,монстр,чудовис,істот|mobs,creatures|mobs", "зомбі|zombie|mobs", "бос|boss|bosses",
            "маг,чар,закля|magic|magic", "відьм|witch,magic|magic",
            "технолог,механ,механізм,завод,фабрик,електр|technology,machines|tech", "робот|robot|tech",
            "будів,будува,будинк,споруд,архітект|building|building", "декор,прикрас,інтер'єр|decoration|decoration",
            "їж,страв,готува,кухн|food,cooking|food", "напо|drinks|food",
            "ферм,фермер,урожа,врожа,рослин,вирощ,городи,город|farming,crops|farming",
            "вимір,портал|dimension|dimensions", "біом,генерац|biomes|adventure",
            "пригод,квест|adventure,quest|adventure", "данж,підземел,печер|dungeon,caves|adventure", "структур,замок,замк|structures|adventure",
            "село,сел,селян,житель,жител|village,villager|adventure",
            "оптиміз,фпс,лаг,гальм,швидкод,продуктив|performance,optimization|optimization",
            "інтерфейс,меню,худ|hud,interface|interface", "карт,мінікарт,мапа,мапу|minimap,map|interface",
            "рюкзак,наплічник|backpack|other", "скрин,сховищ,склад|storage|other", "магазин,торгів|shop,trading|other",
            "реаліст|realistic|realistic", "простий,прості,простих,мінімаліст|simplistic|simplistic", "текстур|textures|",
            "світл,освітл,лампа,ламп|lighting|decoration", "шейдер|shaders|", "їжак|hedgehog|animals",
        };

        static readonly HashSet<string> Stop = new HashSet<string>(("хочу хотів хотіла мені мод моди модів модпак на про для з із зі та і й або в у по що щоб як " +
            "більше більш нові нових новий нова нове новими багато різні різних додає додати додав є це такий який які гра гри майнкрафт " +
            "ресурспак ресурспаки ресурс пак паки знайди покажи будь ласка дуже гарні гарний красиві красивий").Split(' '));

        static readonly List<KeyValuePair<string, string[]>> Stems = Table
            .Select(row => row.Split('|'))
            .SelectMany(p => p[0].Split(',').Distinct().Select(stem => new KeyValuePair<string, string[]>(stem, p)))
            .OrderByDescending(x => x.Key.Length).ToList();

        public static SearchQuery Parse(string text)
        {
            var result = new SearchQuery();
            var low = (text ?? "").ToLowerInvariant().Replace('’', '\'').Replace('ʼ', '\'');
            foreach (Match m in Regex.Matches(low, @"[\p{L}\d][\p{L}\d'\-]*"))
            {
                var word = m.Value;
                if (Stop.Contains(word)) continue;
                if (!Regex.IsMatch(word, @"\p{IsCyrillic}")) { Add(result, word); continue; }
                var found = Stems.FirstOrDefault(s => word.StartsWith(s.Key, StringComparison.Ordinal));
                if (found.Value == null) { result.Unknown.Add(word); continue; }
                foreach (var term in found.Value[1].Split(',')) Add(result, term);
                if (result.Category.Length == 0) result.Category = found.Value[2];
            }
            return result;
        }

        static void Add(SearchQuery q, string term) { if (!q.Terms.Contains(term)) q.Terms.Add(term); }
    }
}
