"""
Builds the tracker's drop table and shop prices for MapleStory Classic World (MCW) from HeavenMS's data.

HeavenMS (https://github.com/ronancpl/HeavenMS, AGPL-3.0) is a v83 server: its monster and item IDs are GMS's, which
differ from Classic World's, so everything is matched by NAME through HeavenMS's String.wz files and maplestory.io's
MCW lists. Output (embedded in MapleTracker.Core, src/MapleTracker.Core/GameData/Data):

- drops.json: { "<MCW monster name>": ["<MCW item name>", ...] } for every MCW monster that HeavenMS has drops for.
  Only items that exist in the MCW item list. HeavenMS's global drops (drop_data_global: NX cards, Chaos Scrolls,
  Flaming Feathers on every monster) are that server's own setting, not the game's, and are left out.
- shop-prices.json: { "<MCW item name>": price } for potions and food: the median price over every NPC shop that
  sells it after db_database.sql (db_shopupdate.sql, HeavenMS's own extra shops, is not run).

HeavenMS's db_drops.sql is a script (it fills a temporary table, deletes and copies rows, then builds drop_data), so
it is run in MariaDB/MySQL rather than read as text, and the final tables are exported:

    mysql -e "CREATE DATABASE heavenms"
    mysql heavenms < <heavenms>/sql/db_database.sql
    mysql heavenms < <heavenms>/sql/db_drops.sql
    mysql -B heavenms -e "SELECT dropperid, itemid FROM drop_data WHERE itemid > 0" > drop_data.tsv
    mysql -B heavenms -e "SELECT shopid, itemid, price FROM shopitems" > shopitems.tsv

Then (needs network for maplestory.io; a HeavenMS checkout with wz/String.wz/):
    python3 tools/DropTable/generate.py <heavenms-dir> <dir with the .tsv files> [<maplestory.io cache dir>]
"""
import collections, json, os, re, statistics, sys, time, urllib.request


HEAVEN = sys.argv[1]
TABLES = sys.argv[2]
CACHE = sys.argv[3] if len(sys.argv) > 3 else os.path.join(os.path.dirname(__file__), ".cache")
OUT = os.path.join(os.path.dirname(__file__), "..", "..", "src", "MapleTracker.Core", "GameData", "Data")
VERSION = "1.2"


def io(path):
    os.makedirs(CACHE, exist_ok=True)
    file = os.path.join(CACHE, path.replace("/", "_") + ".json")
    if not os.path.exists(file):
        req = urllib.request.Request(f"https://maplestory.io/api/MCW/{VERSION}/{path}", headers={"Accept": "application/json", "User-Agent": "MapleTracker-DropTable"})
        with urllib.request.urlopen(req, timeout=120) as r, open(file, "wb") as f:
            f.write(r.read())
        time.sleep(1)
    return json.load(open(file, encoding="utf-8"))


def unescape(s):
    return s.replace("&apos;", "'").replace("&quot;", '"').replace("&lt;", "<").replace("&gt;", ">").replace("&amp;", "&").strip()


def wz_names(file):
    """id -> name from a String.wz XML file (the first name under each numbered imgdir)."""
    out, cur = {}, None
    for line in open(file, encoding="utf-8", errors="replace"):
        m = re.search(r'<imgdir name="(\d+)"', line)
        if m:
            cur = int(m.group(1))
            continue
        m = re.search(r'<string name="name" value="([^"]*)"', line)
        if m and cur is not None and cur not in out:
            out[cur] = unescape(m.group(1))
    return out


def key(name):
    """Names compared without case, spaces and punctuation ("Jr. Necki" = "Jr Necki")."""
    return re.sub(r"[^a-z0-9]", "", name.lower())


def tsv(name):
    """A table exported with mysql -B: a header line, then tab-separated rows."""
    lines = open(os.path.join(TABLES, name), encoding="utf-8").read().splitlines()
    cols = lines[0].split("\t")
    return [dict(zip(cols, l.split("\t"))) for l in lines[1:] if l]


wz = os.path.join(HEAVEN, "wz", "String.wz")
gms_mob = wz_names(os.path.join(wz, "Mob.img.xml"))
gms_item = {}
for f in ["Consume", "Etc", "Eqp", "Ins"]:
    gms_item.update(wz_names(os.path.join(wz, f + ".img.xml")))

mcw_mobs = [m for m in io("mob") if m.get("name")]
mcw_items = [i for i in io("item") if i.get("name")]
item_by_key = {}
for i in mcw_items:
    item_by_key.setdefault(key(i["name"]), i)

gms_drops = collections.defaultdict(set)
for r in tsv("drop_data.tsv"):
    if int(r["itemid"]) > 0:
        gms_drops[int(r["dropperid"])].add(int(r["itemid"]))
gms_mobs_by_key = collections.defaultdict(list)
for i, n in gms_mob.items():
    gms_mobs_by_key[key(n)].append(i)

drops, missing, unnamed = {}, [], set()
for m in sorted(mcw_mobs, key=lambda m: m["id"]):
    items = set()
    found = False
    for gid in gms_mobs_by_key.get(key(m["name"]), []):
        if gid not in gms_drops:
            continue
        found = True
        for item in gms_drops[gid]:
            mcw = item_by_key.get(key(gms_item.get(item, "")))
            if mcw:
                items.add(mcw["name"])
            else:
                unnamed.add(gms_item.get(item, str(item)))
    if found:
        drops[m["name"]] = sorted(set(drops.get(m["name"], [])) | items)
    elif m["name"] not in drops:
        missing.append(m["name"])


def consumable(i):
    t = i.get("typeInfo") or {}
    return t.get("overallCategory") == "Use" and t.get("category") == "Consumable" and \
        t.get("subCategory") in ("Potion", "Food and Drink", "Status Cure", "Consumable")


prices = collections.defaultdict(list)
for r in tsv("shopitems.tsv"):
    price = int(r["price"])
    mcw = item_by_key.get(key(gms_item.get(int(r["itemid"]), "")))
    if price > 0 and mcw and consumable(mcw):
        prices[mcw["name"]].append(price)
shop = {name: round(statistics.median(p)) for name, p in sorted(prices.items())}

os.makedirs(OUT, exist_ok=True)
with open(os.path.join(OUT, "drops.json"), "w", encoding="utf-8") as f:
    json.dump(drops, f, ensure_ascii=False, indent=0, sort_keys=True)
with open(os.path.join(OUT, "shop-prices.json"), "w", encoding="utf-8") as f:
    json.dump(shop, f, ensure_ascii=False, indent=0, sort_keys=True)

print(f"MCW monsters: {len({m['name'] for m in mcw_mobs})} names; with drops: {len(drops)}")
print("Without drops in HeavenMS:", ", ".join(sorted(set(missing) - set(drops))))
print(f"Drop entries: {sum(len(v) for v in drops.values())}; HeavenMS drops not in MCW's item list: {len(unnamed)}")
print(f"Shop prices: {len(shop)} potions and food")
