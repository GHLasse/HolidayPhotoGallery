'''Writes src/PhotoGallery.Core/Music/songwords.json: the words a song's name is searched for when a show's places or
themes are matched to it. Cities (the Unicode CLDR time zone cities from Babel, plus big ones it lacks), the languages and
peoples of countries, continents and regions, and themes, each in the five app languages. Run it again to update
(pip install babel).'''
import json, sys
from babel import Locale
from babel.core import get_global
from babel.languages import get_official_languages

LANGS = ['en', 'de', 'es', 'ar', 'zh_Hans']
locales = {l: Locale.parse(l) for l in LANGS}

def unique(names):
    seen, out = set(), []
    for n in names:
        if n and n.casefold() not in seen:
            seen.add(n.casefold()); out.append(n)
    return out

# Big cities that are no time zone city, and other spellings. "country|names separated by ,"
MORE_CITIES = '''CN|Beijing,Peking,Pekín,بكين,北京
CN|Shanghai,Schanghai,Shanghái,شنغهاي,上海
CN|Guangzhou,Canton,Kanton,Cantón,广州
CN|Shenzhen,深圳
CN|Xi'an,Xian,西安
CN|Chengdu,成都
CN|Hangzhou,杭州
CN|Guilin,桂林
JP|Kyoto,Kioto,京都
JP|Osaka,大阪
IN|Delhi,New Delhi,Neu-Delhi,Nueva Delhi,دلهي,德里,新德里
IN|Mumbai,Bombay,مومباي,孟买
IN|Jaipur,斋浦尔
IN|Agra,阿格拉
IN|Goa,果阿
US|New York,New York City,Nueva York,نيويورك,纽约
US|Manhattan,曼哈顿
US|Brooklyn,布鲁克林
US|San Francisco,旧金山
US|Las Vegas,拉斯维加斯
US|Miami,迈阿密
US|Boston,波士顿
US|Seattle,西雅图
US|Memphis,孟菲斯
US|Nashville,纳什维尔
US|New Orleans,Nueva Orleans,新奥尔良
US|Washington,华盛顿
IT|Venice,Venedig,Venecia,Venezia,البندقية,威尼斯
IT|Florence,Florenz,Florencia,Firenze,فلورنسا,佛罗伦萨
IT|Naples,Neapel,Nápoles,Napoli,那不勒斯
IT|Milan,Mailand,Milán,Milano,米兰
IT|Verona,维罗纳
FR|Marseille,Marsella,马赛
FR|Nice,Nizza,Niza,尼斯
ES|Barcelona,برشلونة,巴塞罗那
ES|Seville,Sevilla,إشبيلية,塞维利亚
ES|Valencia,瓦伦西亚
ES|Granada,格拉纳达
DE|Munich,München,Múnich,ميونخ,慕尼黑
DE|Hamburg,Hamburgo,汉堡
DE|Cologne,Köln,Colonia,科隆
DE|Dresden,Dresde,德累斯顿
DE|Heidelberg,海德堡
AT|Salzburg,Salzburgo,萨尔茨堡
CH|Geneva,Genf,Ginebra,Genève,日内瓦
GB|Liverpool,利物浦
GB|Manchester,曼彻斯特
GB|Edinburgh,Edimburgo,爱丁堡
PT|Porto,Oporto,波尔图
TR|Antalya,安塔利亚
MA|Marrakech,Marrakesh,Marrakesch,Marrakech,مراكش,马拉喀什
EG|Alexandria,Alejandría,الإسكندرية,亚历山大
EG|Luxor,الأقصر,卢克索
ZA|Cape Town,Kapstadt,Ciudad del Cabo,كيب تاون,开普敦
BR|Rio de Janeiro,Rio,ريو دي جانيرو,里约热内卢
CU|Santiago de Cuba
AU|Sydney,Sídney,سيدني,悉尼
AE|Abu Dhabi,Abu Dabi,أبو ظبي,阿布扎比
VN|Hanoi,Hanói,河内
TH|Chiang Mai,清迈
ID|Bali,巴厘岛
NP|Kathmandu,Katmandú,加德满都
PE|Cusco,Cuzco,库斯科
RU|Saint Petersburg,St. Petersburg,Sankt Petersburg,San Petersburgo,圣彼得堡
'''

def cities():
    rows = [{'c': l.split('|')[0], 'n': unique(l.split('|')[1].split(','))} for l in MORE_CITIES.strip().split('\n')]
    countries = get_global('zone_territories')
    for zone, country in sorted(countries.items()):
        area = zone.split('/')[0]
        if area in ('Etc', 'Antarctica') or '/' not in zone or len(country) != 2:
            continue
        english = zone.split('/')[-1].replace('_', ' ')
        names = [english] + [locales[l].time_zones.get(zone, {}).get('city') for l in LANGS]
        rows.append({'c': country, 'n': unique(names)})
    return rows

# Peoples and other words for a country, beside the names of its languages.
PEOPLES = {
    'DE': 'German,Germans,Deutschen,Deutsche,alemán,alemana', 'AT': 'Austrian,österreichisch,austríaco', 'CH': 'Swiss,Schweizer,suizo',
    'FR': 'French,Französin,Franzosen,francés,francesa', 'IT': 'Italian,Italiano,Italiana,Italiener', 'ES': 'Spanish,Spaniard,España,Spanier,español,española',
    'PT': 'Portuguese,portugiesisch,portugués', 'GB': 'British,English,Scottish,Welsh,britisch,británico,Highland,Highlands', 'IE': 'Irish,irisch,irlandés',
    'US': 'American,America,Amerika,Amerikaner,americano,Alabama,Alaska,Arizona,Arkansas,California,Kalifornien,Colorado,Connecticut,Delaware,Florida,Georgia,Hawaii,Idaho,Illinois,Indiana,Iowa,Kansas,Kentucky,Louisiana,Maine,Maryland,Massachusetts,Michigan,Minnesota,Mississippi,Missouri,Montana,Nebraska,Nevada,New Hampshire,New Jersey,New Mexico,North Carolina,North Dakota,Ohio,Oklahoma,Oregon,Pennsylvania,Rhode Island,South Carolina,South Dakota,Tennessee,Texas,Utah,Vermont,Virginia,Wisconsin,Wyoming',
    'CA': 'Canadian,kanadisch,canadiense', 'MX': 'Mexican,mexikanisch,mexicano,mexicana', 'BR': 'Brazilian,Brasil,brasilianisch,brasileño', 'AR': 'Argentinian,argentinisch,argentino',
    'CU': 'Cuban,kubanisch,cubano,cubana,Havana,Habana', 'JM': 'Jamaican,jamaikanisch,jamaicano', 'CN': 'Chinese,chinesisch,chino,china', 'JP': 'Japanese,japanisch,japonés,Nippon',
    'KR': 'Korean,koreanisch,coreano', 'IN': 'Indian,indisch,indio,Bollywood', 'TH': 'Thai,thailändisch,tailandés', 'VN': 'Vietnamese,vietnamesisch,vietnamita',
    'ID': 'Indonesian,indonesisch,indonesio', 'GR': 'Greek,griechisch,griego', 'TR': 'Turkish,türkisch,turco', 'EG': 'Egyptian,ägyptisch,egipcio,Nile,Nil,Nilo,النيل',
    'MA': 'Moroccan,marokkanisch,marroquí', 'ZA': 'South African,südafrikanisch,sudafricano', 'KE': 'Kenyan,kenianisch,keniano', 'TZ': 'Tanzanian,Serengeti,Kilimanjaro,Zanzibar,Sansibar',
    'NL': 'Dutch,niederländisch,holländisch,holandés', 'BE': 'Belgian,belgisch,belga', 'DK': 'Danish,dänisch,danés', 'NO': 'Norwegian,norwegisch,noruego', 'SE': 'Swedish,schwedisch,sueco',
    'FI': 'Finnish,finnisch,finlandés', 'IS': 'Icelandic,isländisch,islandés', 'PL': 'Polish,polnisch,polaco', 'CZ': 'Czech,tschechisch,checo', 'HU': 'Hungarian,ungarisch,húngaro',
    'HR': 'Croatian,kroatisch,croata', 'RU': 'Russian,russisch,ruso', 'AU': 'Australian,Aussie,australisch,australiano', 'NZ': 'Kiwi,neuseeländisch', 'PE': 'Peruvian,peruanisch,peruano,Andes,Anden',
}

def peoples():
    out = {}
    for code, names in PEOPLES.items():
        out[code] = names.split(',')
    for code in sorted(Locale.parse('en').territories):
        if len(code) != 2 or not code.isalpha():
            continue
        langs = get_official_languages(code, de_facto=True)
        # The main language only, and only where its name points to one country (not Arabic, Spanish, English...).
        if langs:
            lang = langs[0]
            if lang not in ('en', 'es', 'ar', 'fr', 'pt', 'de', 'zh', 'ru', 'zh_Hant'):
                names = [locales[l].languages.get(lang) for l in LANGS]
                out[code] = unique(out.get(code, []) + [n for n in names if n])
    return out

# Continents and wider regions (CLDR codes for their names), with the countries in each.
REGIONS = {
    '002': ('', 'DZ AO BJ BW BF BI CM CV CF TD KM CG CD CI DJ EG GQ ER SZ ET GA GM GH GN GW KE LS LR LY MG MW ML MR MU MA MZ NA NE NG RW ST SN SC SL SO ZA SS SD TZ TG TN UG ZM ZW RE'),
    '150': ('', 'AL AD AT BY BE BA BG HR CY CZ DK EE FI FR DE GI GR HU IS IE IT XK LV LI LT LU MT MD MC ME NL MK NO PL PT RO RU SM RS SK SI ES SE CH UA GB VA FO'),
    '142': ('', 'AF AM AZ BH BD BT BN KH CN GE HK IN ID IR IQ IL JP JO KZ KW KG LA LB MO MY MV MN MM NP KP KR OM PK PS PH QA SA SG LK SY TW TJ TH TL TR TM AE UZ VN YE'),
    '009': ('', 'AU NZ FJ PG SB VU NC PF WS TO KI FM MH PW NR TV CK GU'),
    '005': ('', 'AR BO BR CL CO EC FK GF GY PY PE SR UY VE'),
    '013': ('', 'BZ CR SV GT HN MX NI PA'),
    '021': ('', 'US CA BM GL'),
    '029': ('Karibik', 'AG AW BS BB CU CW DM DO GD GP HT JM MQ PR KN LC VC SX TT TC VG VI KY BQ AI'),
    '030': ('', 'CN HK JP KP KR MO MN TW'),
    '035': ('', 'BN KH ID LA MY MM PH SG TH TL VN'),
    '145': ('Orient,Arabia', 'BH IQ JO KW LB OM PS QA SA SY AE YE'),
    '015': ('Sahara', 'DZ EG LY MA SD TN'),
    '154': ('Scandinavia,Skandinavien,Escandinavia,Nordic', 'DK FI IS NO SE'),
}

def regions():
    out = []
    for code, (more, countries) in REGIONS.items():
        names = unique([locales[l].territories.get(code) for l in LANGS] + [n for n in more.split(',') if n])
        out.append({'n': names, 'c': countries.split()})
    out.append({'n': ['Mediterranean', 'Mittelmeer', 'Mediterráneo', 'المتوسط', '地中海'],
                'c': 'ES FR IT GR HR MT CY TR AL ME SI MC'.split()})
    return out

# Themes: "words" are looked for in song names, "tags" in the photos' tags (English and German as the built-in tags and
# tag packs write them, plus the other app languages). Both in the five app languages.
def theme(ident, words, tags=None):
    w = unique(words.split(','))
    return {'id': ident, 'words': w, 'tags': unique((tags or words).split(','))}

THEMES = [
    theme('safari', 'safari,lion,lions,elephant,elephants,giraffe,zebra,rhino,hippo,leopard,cheetah,Löwe,Löwen,Elefant,Elefanten,Nashorn,Nilpferd,león,leones,elefante,jirafa,cebra,أسد,الأسد,فيل,زرافة,狮子,大象,长颈鹿,斑马'),
    theme('beach', 'beach,beaches,Strand,Strände,playa,playas,شاطئ,الشاطئ,海滩,沙滩'),
    theme('sea', 'sea,ocean,waves,Meer,Ozean,Wellen,mar,océano,olas,بحر,البحر,大海,海洋'),
    theme('snow', 'snow,snowflake,Schnee,nieve,ثلج,الثلج,雪,冬天', 'snow,Schnee,nieve,ثلج,雪,winter,Winter,invierno,ski,skiing,Ski'),
    theme('rain', 'rain,rainy,raindrops,Regen,lluvia,مطر,المطر,下雨,雨天', 'rain,Regen,lluvia,مطر,雨,umbrella,Regenschirm'),
    theme('sun', 'sun,sunshine,sunny,sunset,sunrise,Sonne,Sonnenschein,Sonnenuntergang,Sonnenaufgang,sol,atardecer,amanecer,شمس,الشمس,غروب,阳光,太阳,日落,日出', 'sun,Sonne,sunset,sunrise,Sonnenuntergang,Sonnenaufgang,atardecer,amanecer,غروب,日落,日出'),
    theme('mountains', 'mountain,mountains,Berg,Berge,Gipfel,Alpen,Alps,montaña,montañas,جبل,الجبال,高山,群山', 'mountain,mountains,Berg,Berge,montaña,montañas,جبل,جبال,山'),
    theme('desert', 'desert,dunes,Wüste,desierto,صحراء,الصحراء,沙漠'),
    theme('river', 'river,Fluss,río,نهر,النهر,河流,江河'),
    theme('lake', 'lake,Lago,See am,lago,بحيرة,湖泊', 'lake,See,lago,بحيرة,湖'),
    theme('flowers', 'flower,flowers,blossom,Blume,Blumen,Blüte,flor,flores,زهور,ورد,鲜花,花朵'),
    theme('horses', 'horse,horses,Pferd,Pferde,caballo,caballos,حصان,骏马', 'horse,Pferd,caballo,حصان,马'),
    theme('dogs', 'dog,dogs,puppy,Hund,Hunde,perro,perros,كلب,小狗', 'dog,Hund,perro,كلب,狗'),
    theme('cats', 'cat,cats,kitten,Katze,Katzen,gato,gatos,قطة,小猫', 'cat,Katze,gato,قطة,猫'),
    theme('bicycles', 'bicycle,bicycles,bike,bikes,Fahrrad,Fahrräder,bicicleta,bicicletas,دراجة,自行车', 'bicycle,bike,cycling,Fahrrad,bicicleta,دراجة,自行车'),
    theme('trains', 'train,trains,railway,Zug,Eisenbahn,tren,قطار,火车', 'train,Zug,tren,قطار,火车'),
    theme('boats', 'boat,boats,sailing,Boot,Boote,segeln,barco,barca,قارب,帆船', 'boat,ship,sailboat,Boot,Schiff,barco,قارب,船'),
    theme('night', 'night,midnight,Nacht,noche,ليل,الليل,夜晚,星夜', 'night,Nacht,noche,ليل,夜景,夜'),
    theme('wedding', 'wedding,bride,Hochzeit,Braut,boda,novia,زفاف,عرس,婚礼', 'wedding,bride,Hochzeit,Braut,boda,زفاف,婚礼'),
    theme('love', 'love,Liebe,amor,الحب,حب,爱情', 'wedding,couple,kiss,Hochzeit,Paar,Kuss,boda,pareja,زفاف,婚礼,情侣'),
    theme('birthday', 'birthday,Geburtstag,cumpleaños,عيد ميلاد,生日', 'birthday,birthday cake,Geburtstag,Geburtstagstorte,cumpleaños,عيد ميلاد,生日'),
    theme('christmas', 'christmas,xmas,Santa,Weihnacht,Weihnachten,Weihnachts,navidad,navideño,الميلاد,الكريسماس,圣诞,圣诞节', 'christmas,Christmas market,christmas tree,Weihnachten,Weihnachtsmarkt,Weihnachtsbaum,navidad,الميلاد,圣诞'),
    theme('kids', 'kids,children,Kinder,Kinderlied,niños,infantil,أطفال,الأطفال,儿歌,儿童', 'child,children,kids,baby,Kind,Kinder,niño,niños,طفل,أطفال,儿童,婴儿'),
]

data = {'cities': cities(), 'peoples': peoples(), 'regions': regions(), 'themes': THEMES}
path = sys.argv[1] if len(sys.argv) > 1 else 'src/PhotoGallery.Core/Music/songwords.json'
json.dump(data, open(path, 'w', encoding='utf-8'), ensure_ascii=False, separators=(',', ':'))
print(len(data['cities']), len(data['peoples']), len(data['regions']), len(data['themes']))
