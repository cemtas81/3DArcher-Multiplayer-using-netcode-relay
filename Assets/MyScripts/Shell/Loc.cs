using System;
using System.Collections.Generic;
using UnityEngine;

public enum GameLanguage { English = 0, Turkish = 1 }

/// <summary>
/// The game's words in English, with a Turkish translation for each. Code writes the English text and
/// passes it through <see cref="T"/>; a text that has no translation stays in English.
/// </summary>
public static class Loc
{
    public static GameLanguage Language { get; private set; } = GameLanguage.English;

    /// <summary>Raised after the language changes, so screens can write their words again.</summary>
    public static event Action Changed;

    public static void SetLanguage(GameLanguage language)
    {
        if (language == Language) return;
        Language = language;
        Changed?.Invoke();
    }

    /// <summary>The player's language when they have not chosen one: Turkish on a Turkish system, English elsewhere.</summary>
    public static GameLanguage SystemDefault => Application.systemLanguage == SystemLanguage.Turkish ? GameLanguage.Turkish : GameLanguage.English;

    public static string NameOf(GameLanguage language) => language == GameLanguage.Turkish ? "Türkçe" : "English";

    public static string T(string english)
    {
        if (Language == GameLanguage.Turkish && english != null && s_Turkish.TryGetValue(english, out var turkish)) return turkish;
        return english;
    }

    /// <summary><see cref="T"/> for a text with {0}-style blanks.</summary>
    public static string F(string english, params object[] values) => string.Format(T(english), values);

    private static readonly Dictionary<string, string> s_Turkish = new Dictionary<string, string>
    {
        // Characters
        { "Blacksmith", "Demirci" },
        { "Rider", "Süvari" },
        { "Soldier", "Asker" },
        { "Player", "Oyuncu" },
        { "Player {0}", "Oyuncu {0}" },
        { "(you)", "(sen)" },

        // Match HUD
        { "HEALTH", "CAN" },
        { "<b>Left click</b>: press, pull back, let go for a straight shot", "<b>Sol tık</b>: bas, geri çek, bırakınca düz atar" },
        { "<b>Right click</b>: press, pull back, let go for an arcing shot", "<b>Sağ tık</b>: bas, geri çek, bırakınca kavisli atar" },
        { "Pull further for a stronger shot; let go unpulled to cancel", "Ne kadar çekersen o kadar güçlü atar; çekmeden bırakırsan iptal" },
        { "<b>WASD</b>: run   <b>Shift</b>: sprint   <b>Space</b>: jump   <b>Q / E</b>: camera", "<b>WASD</b>: koş   <b>Shift</b>: depar   <b>Space</b>: zıpla   <b>Q / E</b>: kamera" },
        { "<b>Ctrl / F</b>: dash   <b>Wheel</b>: zoom   <b>Tab</b>: scores   <b>F1</b>: help   <b>Esc</b>: menu", "<b>Ctrl / F</b>: atıl   <b>Tekerlek</b>: yakınlaş   <b>Tab</b>: skorlar   <b>F1</b>: yardım   <b>Esc</b>: menü" },
        { "Let go with an opponent under the line (an arc locks onto one): the arrow is sealed and follows them. Dash to shake one off", "Rakip çizginin altındayken bırak (aşırtma rakibe kilitlenir): ok ona mühürlenir ve onu izler. Mühürden atılarak kurtul" },
        { "DASH!", "ATIL!" },
        { "DASH", "ATILMA" },
        { "CLOSE CALL!", "KIL PAYI!" },
        { "Shoot balloons for power-ups, shoot ropes to drop traps, blow up barrels!", "Güçlendirme için balonları vur, tuzakları düşürmek için iplerini vur, varilleri patlat!" },
        { "MATCH OVER", "MAÇ BİTTİ" },
        { "PLAYER<pos=46%>KILLS<pos=60%>DEATHS<pos=74%>STREAK<pos=87%>HITS", "OYUNCU<pos=46%>LEŞ<pos=60%>ÖLÜM<pos=74%>SERİ<pos=87%>İSABET" },
        { "LET GO!", "BIRAK!" },
        { "PERFECT!", "KUSURSUZ!" },
        { "LONG SHOT!", "UZUN ATIŞ!" },
        { "PIERCING!", "DELİCİ!" },
        { "PIERCING ARROW READY", "DELİCİ OK HAZIR" },
        { "Your next arrow goes through opponents", "Sıradaki okun rakiplerin içinden geçer" },
        { "HIT STREAK", "İSABET SERİSİ" },
        { "MOST ACCURATE: {0} ({1}%)", "EN İSABETLİ OKÇU: {0} (%{1})" },
        { "Full draw, then let go at once: PERFECT shot. 3 hits in a row: a piercing arrow", "Tam çek, hemen bırak: KUSURSUZ atış. Art arda 3 isabet: delici ok" },
        { "DOUBLE KILL!", "ÇİFTE LEŞ!" },
        { "TRIPLE KILL!", "ÜÇLEME!" },
        { "QUAD KILL!", "DÖRTLEME!" },
        { "UNSTOPPABLE!", "DURDURULAMAZ!" },
        { "HEADSHOT!", "KAFADAN!" },
        { "KILL!", "LEŞ!" },
        { "[HEADSHOT]", "[KAFADAN]" },
        { "[EXPLOSION]", "[PATLAMA]" },
        { "[FIRE]", "[ATEŞ]" },
        { "[CRUSHED]", "[EZİLDİ]" },
        { "[DROWNED]", "[SUYA DÜŞTÜ]" },
        { "[BARREL]", "[VARİL]" },
        { "[ICE]", "[BUZ]" },
        { "[SHOCKWAVE]", "[ŞOK DALGASI]" },
        { "[ARROW]", "[OK]" },
        { "shot you in the head", "seni kafadan vurdu" },
        { "blew you up", "seni havaya uçurdu" },
        { "set you on fire", "seni yaktı" },
        { "crushed you", "seni ezdi" },
        { "knocked you into the water", "seni suya düşürdü" },
        { "blew up a barrel", "varili patlattı" },
        { "froze you", "seni dondurdu" },
        { "flattened you", "seni yere serdi" },
        { "shot you", "seni vurdu" },
        { "Caught in your own blast", "Kendi patlamana yakalandın" },
        { "You burned", "Yandın" },
        { "You were crushed", "Ezildin" },
        { "You fell into the water", "Suya düştün" },
        { "A barrel blew up", "Varil patladı" },
        { "You died", "Öldün" },
        { "GO!", "BAŞLA!" },
        { "READY", "HAZIR" },
        { "ROUND {0}", "{0}. TUR" },
        { "FIRST TO {0} KILLS WINS", "İLK {0} LEŞ KAZANIR" },
        { "OVER", "BİTTİ" },
        { "WINNER: {0}", "KAZANAN: {0}" },
        { "DRAW!", "BERABERE!" },
        { "Next round in {0} seconds", "Yeni tur {0} saniye içinde" },
        { "SPEED", "HIZ" },
        { "SHIELD", "KALKAN" },
        { "FIRE", "ATEŞ" },
        { "BURNING", "YANIYORSUN" },
        { "ICE", "BUZ" },
        { "SLOWED", "YAVAŞLADIN" },
        { "YOU DIED", "ÖLDÜN" },
        { "Respawn in {0}", "Yeniden doğuş: {0}" },
        { "(look around with WASD)", "(WASD ile etrafı izle)" },

        // Power-ups
        { "ARROW RAIN", "OK YAĞMURU" },
        { "100 arrows in one shot", "Tek atışta 100 ok" },
        { "TRIPLE SHOT", "ÜÇLÜ OK" },
        { "3 arrows in a fan", "Yelpaze halinde 3 ok" },
        { "EXPLOSIVE ARROW", "PATLAYICI OK" },
        { "Explodes where it lands", "Düştüğü yerde patlar" },
        { "FIRE ARROW", "ATEŞ OKU" },
        { "Sets everyone around where it lands on fire", "Düştüğü yerin çevresindeki herkesi yakar" },
        { "ICE ARROW", "BUZ OKU" },
        { "Freezes and slows everyone around where it lands", "Düştüğü yerin çevresindekileri dondurur, yavaşlatır" },
        { "TELEPORT ARROW", "IŞINLANMA OKU" },
        { "Teleports you where it lands", "Okun düştüğü yere ışınlanırsın" },
        { "GIANT ARROW", "DEV OK" },
        { "Huge arrow; its landing knocks back everyone around", "Kocaman ok; düştüğü yerde çevresini savurur" },
        { "BOUNCING ARROW", "SEKEN OK" },
        { "Bounces off walls 3 times", "Duvarlardan 3 kez seker" },
        { "Run very fast for 8 seconds", "8 saniye çok hızlı koşarsın" },
        { "Absorbs 75 damage", "75 hasar emer" },
        { "Restores 50 health", "50 can" },

        // Title and menus
        { "PARTY ARENA", "PARTİ ARENASI" },
        { "PLAY ONLINE", "ÇEVRİMİÇİ OYNA" },
        { "SETTINGS", "AYARLAR" },
        { "QUIT", "ÇIKIŞ" },
        { "MENU", "MENÜ" },
        { "RESUME", "DEVAM ET" },
        { "CONTROLS", "KONTROLLER" },
        { "LEAVE MATCH", "MAÇTAN AYRIL" },
        { "QUIT GAME", "OYUNDAN ÇIK" },
        { "The match keeps running while this menu is open.", "Bu menü açıkken maç devam ediyor." },
        { "Early build", "Erken sürüm" },
        { "Tip: pull with right click for an arcing shot over cover.", "İpucu: sağ tıkla gerip siperin üstünden kavisli at." },
        { "Tip: shoot balloons for power-ups; the rarer ones are smaller.", "İpucu: güçlendirme için balonları vur; nadir olanlar daha küçük." },
        { "Tip: a headshot does five times the damage.", "İpucu: kafadan vuruş beş kat hasar verir." },
        { "Tip: shoot the red barrels when someone is near.", "İpucu: biri yakınındayken kırmızı varilleri vur." },

        // Settings
        { "GAME", "OYUN" },
        { "AUDIO", "SES" },
        { "DISPLAY", "GÖRÜNTÜ" },
        { "Language", "Dil" },
        { "Master volume", "Genel ses" },
        { "Music volume", "Müzik sesi" },
        { "Effects volume", "Efekt sesi" },
        { "Display mode", "Ekran modu" },
        { "Fullscreen", "Tam ekran" },
        { "Exclusive fullscreen", "Özel tam ekran" },
        { "Windowed", "Pencere" },
        { "Resolution", "Çözünürlük" },
        { "VSync", "Dikey eşitleme" },
        { "Sealed arrows", "Mühürlü ok" },
        { "On", "Açık" },
        { "Off", "Kapalı" },
        { "Graphics quality", "Grafik kalitesi" },
        { "Low", "Düşük" },
        { "Medium", "Orta" },
        { "High", "Yüksek" },
        { "BACK", "GERİ" },
        { "RESET", "SIFIRLA" },
        { "Changes are saved as you make them.", "Değişiklikler anında kaydedilir." },

        // Dialogs
        { "LEAVE THE MATCH?", "MAÇTAN AYRILINSIN MI?" },
        { "You are hosting this match. Everyone will be sent back to the lobby.", "Bu maçı sen kurdun. Herkes lobiye döner." },
        { "You will go back to the lobby.", "Lobiye dönersin." },
        { "LEAVE", "AYRIL" },
        { "STAY", "KAL" },
        { "QUIT THE GAME?", "OYUNDAN ÇIKILSIN MI?" },
        { "CONNECTION LOST", "BAĞLANTI KOPTU" },
        { "The host left the match or the connection dropped.", "Oyunu kuran ayrıldı ya da bağlantı koptu." },
        { "BACK TO LOBBY", "LOBİYE DÖN" },
        { "Leaving the match...", "Maçtan ayrılıyor..." },

        // Lobby
        { "OPEN MATCHES", "AÇIK MAÇLAR" },
        { "Join a match or create your own.", "Bir maça katıl ya da kendi maçını kur." },
        { "CREATE MATCH", "MAÇ KUR" },
        { "JOIN", "KATIL" },
        { "FULL", "DOLU" },
        { "No open matches right now.", "Şu an açık maç yok." },
        { "Create one and your friends will see it here.", "Bir maç kur, arkadaşların burada görsün." },
        { "Match name", "Maç adı" },
        { "Players", "Oyuncular" },
        { "CREATE", "KUR" },
        { "Archer match {0}", "Okçu maçı {0}" },
        { "HOST", "KURUCU" },
        { "YOU", "SEN" },
        { "NOT READY", "HAZIR DEĞİL" },
        { "I'M READY", "HAZIRIM" },
        { "Open seat", "Boş yer" },
        { "Bots", "Botlar" },
        { "Bot skill", "Bot zorluğu" },
        { "Rookie", "Çaylak" },
        { "Easy", "Kolay" },
        { "Hard", "Zor" },
        { "Extreme", "Ekstrem" },
        { "(bot)", "(bot)" },

        // Match list: online and bot matches
        { "PLAY", "OYNA" },
        { "ONLINE MATCHES", "ÇEVRİMİÇİ MAÇLAR" },
        { "BOT MATCHES", "BOT MAÇLARI" },
        { "You are offline.", "Çevrimdışısın." },
        { "Start right away. Harder further down.", "Hemen başla. Aşağı indikçe zorlaşır." },
        { "Create one, or play a bot match while you wait.", "Bir maç kur ya da beklerken bot maçı oyna." },
        { "No connection.", "Bağlantı yok." },
        { "Bot matches work offline. Online matches need the internet.", "Bot maçları internetsiz de oynanır. Çevrimiçi maçlar için internet gerekir." },
        { "TRY AGAIN", "TEKRAR DENE" },
        { "Still no connection.", "Bağlantı yine kurulamadı." },
        { "Could not start the bot match.", "Bot maçı başlatılamadı." },
        { "{0} bot", "{0} bot" },
        { "{0} bots", "{0} bot" },
        { "Training Grounds", "Talim Alanı" },
        { "Rookie Cove", "Çaylak Koyu" },
        { "Sunny Shore", "Güneşli Kıyı" },
        { "Calm Bay", "Sakin Körfez" },
        { "Windy Ridge", "Rüzgarlı Sırt" },
        { "Archer's Rest", "Okçu Molası" },
        { "Hawk's Nest", "Şahin Yuvası" },
        { "Sharp Eyes", "Keskin Gözler" },
        { "No Mercy", "Merhamet Yok" },
        { "Dead Eye Arena", "Kartal Göz Arenası" },

        // Maps and modes
        { "Forest Island", "Orman Adası" },
        { "Castle Courtyard", "Kale Avlusu" },
        { "War Camp", "Savaş Kampı" },
        { "Random", "Rastgele" },
        { "Deathmatch", "Leş Maçı" },
        { "King of the Hill", "Tepe Hakimi" },
        { "Map", "Harita" },
        { "Mode", "Mod" },

        // King of the Hill
        { "FIRST TO {0} POINTS WINS", "İLK {0} PUAN KAZANIR" },
        { "PLAYER<pos=46%>POINTS<pos=60%>KILLS<pos=74%>DEATHS<pos=87%>HITS", "OYUNCU<pos=46%>PUAN<pos=60%>LEŞ<pos=74%>ÖLÜM<pos=87%>İSABET" },
        { "THE HILL HAS MOVED!", "TEPE YER DEĞİŞTİRDİ!" },
        { "CONTESTED!", "ÇEKİŞMELİ!" },
        { "YOU HOLD THE HILL", "TEPE SENDE" },
        { "HILL: {0}", "TEPE: {0}" },
        { "THE HILL IS FREE", "TEPE BOŞ" },
        { "MOVING IN {0}", "{0} SANİYEDE TAŞINIYOR" },
        { "Moves in {0}", "Yer değiştirmesine {0}" },
        { "HILL {0}m", "TEPE {0}m" },

        // Archer picker
        { "CHARACTER", "KARAKTER" },
        { "CHOOSE YOUR ARCHER", "OKÇUNU SEÇ" },
        { "Only the look changes: every archer plays the same.", "Sadece görünüş değişir: her okçu aynı oynar." },
        { "CHOSEN", "SEÇİLDİ" },
        { "DONE", "TAMAM" },

        // Practice and its tutorial
        { "PRACTICE", "ANTRENMAN" },
        { "Shoot at target dummies on your own and learn the game step by step.", "Hedef mankenlere tek başına atış yap, oyunu adım adım öğren." },
        { "Straight and arcing shots", "Düz ve kavisli atışlar" },
        { "Balloons: power-ups", "Balonlar: güçlendirmeler" },
        { "Traps: shoot the rope to drop them", "Tuzaklar: düşürmek için ipini vur" },
        { "Red barrels: explosions", "Kırmızı variller: patlamalar" },
        { "NO TIME LIMIT", "SÜRE SINIRI YOK" },
        { "(target)", "(hedef)" },
        { "TUTORIAL", "EĞİTİM" },
        { "Straight shot: press <b>left click</b>, pull back, let go, hit a target", "Düz atış: <b>sol tık</b> bas, geri çek, bırak, hedefi vur" },
        { "Arcing shot: press <b>right click</b>, pull back, let go, hit a target", "Kavisli atış: <b>sağ tık</b> bas, geri çek, bırak, hedefi vur" },
        { "Shoot a balloon to win its power-up", "Bir balonu vur, güçlendirmesini kazan" },
        { "Shoot a trap's rope to drop it", "Bir tuzağın ipini vurup düşür" },
        { "Shoot a red barrel to blow it up", "Kırmızı bir varili vurup patlat" },
        { "All done! You are ready for a real match.", "Hepsi tamam! Gerçek bir maça hazırsın." },
        { "Esc: menu", "Esc: menü" },
        { "START", "BAŞLA" },
        { "LEAVE PRACTICE", "ANTRENMANDAN ÇIK" },
        { "LEAVE PRACTICE?", "ANTRENMAN BİTSİN Mİ?" },
        { "You will go back to the main menu.", "Ana menüye döneceksin." },
        { "Going back to the main menu...", "Ana menüye dönülüyor..." },
        { "MAIN MENU", "ANA MENÜ" },
        { "Could not start the practice match.", "Antrenman maçı başlatılamadı." },
        { "START MATCH", "MAÇI BAŞLAT" },
        { "Waiting for everyone to be ready", "Herkesin hazır olması bekleniyor" },
        { "Everyone is ready!", "Herkes hazır!" },
        { "Waiting for players... {0}/{1}", "Oyuncular bekleniyor... {0}/{1}" },

        // Lobby (sample screens)
        { "Logging you in...", "Giriş yapılıyor..." },
        { "Joining Lobby...", "Lobiye katılıyor..." },
        { "Creating Lobby...", "Lobi kuruluyor..." },
        { "Leaving Lobby...", "Lobiden çıkılıyor..." },
        { "Starting the game...", "Oyun başlıyor..." },
        { "Failed joining lobby", "Lobiye katılınamadı" },
        { "Failed creating lobby", "Lobi kurulamadı" },
        { "No lobbies available", "Açık lobi yok" },
        { "Name:", "Ad:" },
        { "Max Players:", "En çok oyuncu:" },
        { "Waiting for players...", "Oyuncular bekleniyor..." },
    };
}
