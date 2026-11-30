using Lector.Shared.Enums;

namespace Lector.Core.EmojiProcessing;

/// <summary>
/// Catálogo de descripciones habladas para emojis frecuentes.
/// <para>
/// Cobertura bilingüe: se traducen todas las descripciones actualmente presentes en
/// <see cref="SpanishNames"/> (emociones, gestos, corazones, naturaleza, celebración,
/// animales, comida, objetos, transporte y banderas). Los emojis fuera del catálogo,
/// o cualquier descripción nueva que se añada en español sin su traducción, usan el
/// fallback estable <see cref="Fallback"/> en ambos idiomas. No se intenta cubrir el
/// Unicode emoji completo.
/// </para>
/// </summary>
internal static class EmojiCatalog
{
    internal const string Fallback = "emoji";

    private static readonly Dictionary<string, string> SpanishNames = new(StringComparer.Ordinal)
    {
        ["😀"] = "cara sonriente", ["😃"] = "cara sonriente", ["😄"] = "cara sonriente",
        ["😁"] = "cara sonriente", ["😊"] = "cara sonriente", ["🙂"] = "cara sonriente",
        ["😂"] = "cara llorando de risa", ["🤣"] = "cara rodando de risa",
        ["😍"] = "cara con ojos de corazón", ["🥰"] = "cara sonriendo con corazones",
        ["😘"] = "cara enviando un beso", ["😉"] = "cara guiñando el ojo",
        ["😎"] = "cara con gafas de sol", ["🤓"] = "cara de nerd",
        ["🧐"] = "cara con monóculo", ["🤔"] = "cara pensativa",
        ["😴"] = "cara durmiendo", ["😪"] = "cara con sueño",
        ["😢"] = "cara llorando", ["😭"] = "cara sollozando",
        ["😡"] = "cara enfadada", ["🤬"] = "cara enfadada con símbolos",
        ["😱"] = "cara gritando de miedo", ["😨"] = "cara asustada",
        ["🥺"] = "cara suplicante", ["😇"] = "cara con halo",
        ["🤗"] = "cara abrazando", ["🤝"] = "apretón de manos",
        ["👋"] = "mano saludando", ["👍"] = "pulgar arriba", ["👎"] = "pulgar abajo",
        ["👏"] = "aplausos", ["🙌"] = "manos arriba", ["👌"] = "señal de ok",
        ["✌️"] = "señal de paz", ["🤞"] = "dedos cruzados", ["🤙"] = "señal de teléfono",
        ["💪"] = "bíceps flexionado", ["🙏"] = "manos juntas",
        ["❤️"] = "corazón rojo", ["🧡"] = "corazón naranja", ["💛"] = "corazón amarillo",
        ["💚"] = "corazón verde", ["💙"] = "corazón azul", ["💜"] = "corazón morado",
        ["🖤"] = "corazón negro", ["💔"] = "corazón roto", ["💖"] = "corazón brillante",
        ["🔥"] = "fuego", ["✨"] = "brillos", ["⭐"] = "estrella", ["🌟"] = "estrella brillante",
        ["🌈"] = "arcoíris", ["☀️"] = "sol", ["🌙"] = "luna", ["☁️"] = "nube",
        ["🌧️"] = "lluvia", ["⚡"] = "rayo", ["❄️"] = "copo de nieve",
        ["🎉"] = "fiesta", ["🎊"] = "confeti", ["🎂"] = "pastel de cumpleaños",
        ["🎁"] = "regalo", ["🏆"] = "trofeo", ["🥇"] = "medalla de oro",
        ["⚽"] = "balón de fútbol", ["🏀"] = "balón de baloncesto", ["🎵"] = "nota musical",
        ["🐶"] = "perro", ["🐱"] = "gato", ["🐭"] = "ratón", ["🐹"] = "hámster",
        ["🐰"] = "conejo", ["🦊"] = "zorro", ["🐻"] = "oso", ["🐼"] = "panda",
        ["🦁"] = "león", ["🐮"] = "vaca", ["🐷"] = "cerdo", ["🐸"] = "rana",
        ["🐵"] = "mono", ["🐔"] = "gallina", ["🐧"] = "pingüino", ["🦉"] = "búho",
        ["🐴"] = "caballo", ["🦄"] = "unicornio", ["🐝"] = "abeja", ["🦋"] = "mariposa",
        ["🍎"] = "manzana", ["🍊"] = "naranja", ["🍋"] = "limón", ["🍉"] = "sandía",
        ["🍇"] = "uvas", ["🍓"] = "fresa", ["🍌"] = "plátano", ["🍞"] = "pan",
        ["🧀"] = "queso", ["🍕"] = "pizza", ["🍔"] = "hamburguesa", ["☕"] = "café",
        ["🍵"] = "té", ["🍺"] = "cerveza", ["🍷"] = "vino",
        ["🚗"] = "coche", ["🚕"] = "taxi", ["🚌"] = "autobús", ["✈️"] = "avión",
        ["🚀"] = "cohete", ["🚲"] = "bicicleta", ["🏠"] = "casa", ["🏢"] = "edificio",
        ["🌍"] = "tierra", ["🗺️"] = "mapa", ["💡"] = "bombilla", ["💻"] = "ordenador",
        ["📱"] = "teléfono móvil", ["☎️"] = "teléfono", ["📧"] = "correo electrónico",
        ["📚"] = "libros", ["📖"] = "libro abierto", ["✏️"] = "lápiz", ["📝"] = "nota",
        ["💰"] = "dinero", ["💵"] = "billete", ["🔒"] = "candado", ["🔑"] = "llave",
        ["✅"] = "marca de verificación", ["❌"] = "equivocación", ["⚠️"] = "advertencia",
        ["❓"] = "signo de interrogación", ["❗"] = "signo de exclamación",
        ["⏰"] = "reloj de alarma", ["⌛"] = "reloj de arena",
        ["👨‍👩‍👧‍👦"] = "familia", ["👩‍💻"] = "mujer tecnóloga", ["👨‍💻"] = "hombre tecnólogo",
        ["🏳️‍🌈"] = "bandera arcoíris", ["🏳️‍⚧️"] = "bandera transgénero",
        ["🇬🇹"] = "bandera de Guatemala", ["🇪🇸"] = "bandera de España",
        ["🇲🇽"] = "bandera de México", ["🇺🇸"] = "bandera de Estados Unidos",
    };

    /// <summary>
    /// Traducción por descripción hablada, no por emoji: así un mismo emoji con
    /// modificadores (variación, tono de piel) comparte traducción sin duplicar claves.
    /// Una descripción sin entrada aquí se narra como <see cref="Fallback"/> en inglés.
    /// </summary>
    private static readonly Dictionary<string, string> EnglishBySpanish = new(StringComparer.Ordinal)
    {
        ["cara sonriente"] = "smiling face",
        ["cara llorando de risa"] = "face with tears of joy",
        ["cara rodando de risa"] = "rolling on the floor laughing",
        ["cara con ojos de corazón"] = "face with heart eyes",
        ["cara sonriendo con corazones"] = "smiling face with hearts",
        ["cara enviando un beso"] = "face blowing a kiss",
        ["cara guiñando el ojo"] = "winking face",
        ["cara con gafas de sol"] = "smiling face with sunglasses",
        ["cara de nerd"] = "nerd face",
        ["cara con monóculo"] = "face with monocle",
        ["cara pensativa"] = "thinking face",
        ["cara durmiendo"] = "sleeping face",
        ["cara con sueño"] = "sleepy face",
        ["cara llorando"] = "crying face",
        ["cara sollozando"] = "sobbing face",
        ["cara enfadada"] = "angry face",
        ["cara enfadada con símbolos"] = "angry face with symbols",
        ["cara gritando de miedo"] = "face screaming in fear",
        ["cara asustada"] = "fearful face",
        ["cara suplicante"] = "pleading face",
        ["cara con halo"] = "smiling face with halo",
        ["cara abrazando"] = "hugging face",
        ["apretón de manos"] = "handshake",
        ["mano saludando"] = "waving hand",
        ["pulgar arriba"] = "thumbs up",
        ["pulgar abajo"] = "thumbs down",
        ["aplausos"] = "clapping hands",
        ["manos arriba"] = "raising hands",
        ["señal de ok"] = "OK hand",
        ["señal de paz"] = "victory hand",
        ["dedos cruzados"] = "crossed fingers",
        ["señal de teléfono"] = "call me hand",
        ["bíceps flexionado"] = "flexed biceps",
        ["manos juntas"] = "folded hands",
        ["corazón rojo"] = "red heart",
        ["corazón naranja"] = "orange heart",
        ["corazón amarillo"] = "yellow heart",
        ["corazón verde"] = "green heart",
        ["corazón azul"] = "blue heart",
        ["corazón morado"] = "purple heart",
        ["corazón negro"] = "black heart",
        ["corazón roto"] = "broken heart",
        ["corazón brillante"] = "sparkling heart",
        ["fuego"] = "fire",
        ["brillos"] = "sparkles",
        ["estrella"] = "star",
        ["estrella brillante"] = "glowing star",
        ["arcoíris"] = "rainbow",
        ["sol"] = "sun",
        ["luna"] = "moon",
        ["nube"] = "cloud",
        ["lluvia"] = "rain",
        ["rayo"] = "lightning bolt",
        ["copo de nieve"] = "snowflake",
        ["fiesta"] = "party popper",
        ["confeti"] = "confetti ball",
        ["pastel de cumpleaños"] = "birthday cake",
        ["regalo"] = "wrapped gift",
        ["trofeo"] = "trophy",
        ["medalla de oro"] = "gold medal",
        ["balón de fútbol"] = "soccer ball",
        ["balón de baloncesto"] = "basketball",
        ["nota musical"] = "musical note",
        ["perro"] = "dog",
        ["gato"] = "cat",
        ["ratón"] = "mouse",
        ["hámster"] = "hamster",
        ["conejo"] = "rabbit",
        ["zorro"] = "fox",
        ["oso"] = "bear",
        ["panda"] = "panda",
        ["león"] = "lion",
        ["vaca"] = "cow",
        ["cerdo"] = "pig",
        ["rana"] = "frog",
        ["mono"] = "monkey",
        ["gallina"] = "chicken",
        ["pingüino"] = "penguin",
        ["búho"] = "owl",
        ["caballo"] = "horse",
        ["unicornio"] = "unicorn",
        ["abeja"] = "bee",
        ["mariposa"] = "butterfly",
        ["manzana"] = "apple",
        ["naranja"] = "orange",
        ["limón"] = "lemon",
        ["sandía"] = "watermelon",
        ["uvas"] = "grapes",
        ["fresa"] = "strawberry",
        ["plátano"] = "banana",
        ["pan"] = "bread",
        ["queso"] = "cheese",
        ["pizza"] = "pizza",
        ["hamburguesa"] = "hamburger",
        ["café"] = "coffee",
        ["té"] = "tea",
        ["cerveza"] = "beer",
        ["vino"] = "wine",
        ["coche"] = "car",
        ["taxi"] = "taxi",
        ["autobús"] = "bus",
        ["avión"] = "airplane",
        ["cohete"] = "rocket",
        ["bicicleta"] = "bicycle",
        ["casa"] = "house",
        ["edificio"] = "building",
        ["tierra"] = "globe",
        ["mapa"] = "map",
        ["bombilla"] = "light bulb",
        ["ordenador"] = "computer",
        ["teléfono móvil"] = "mobile phone",
        ["teléfono"] = "telephone",
        ["correo electrónico"] = "email",
        ["libros"] = "books",
        ["libro abierto"] = "open book",
        ["lápiz"] = "pencil",
        ["nota"] = "memo",
        ["dinero"] = "money",
        ["billete"] = "banknote",
        ["candado"] = "lock",
        ["llave"] = "key",
        ["marca de verificación"] = "check mark",
        ["equivocación"] = "cross mark",
        ["advertencia"] = "warning",
        ["signo de interrogación"] = "question mark",
        ["signo de exclamación"] = "exclamation mark",
        ["reloj de alarma"] = "alarm clock",
        ["reloj de arena"] = "hourglass",
        ["familia"] = "family",
        ["mujer tecnóloga"] = "woman technologist",
        ["hombre tecnólogo"] = "man technologist",
        ["bandera arcoíris"] = "rainbow flag",
        ["bandera transgénero"] = "transgender flag",
        ["bandera de Guatemala"] = "flag of Guatemala",
        ["bandera de España"] = "flag of Spain",
        ["bandera de México"] = "flag of Mexico",
        ["bandera de Estados Unidos"] = "flag of the United States",
    };

    private static readonly string[] SpanishSkinTones =
        { " tono de piel claro", " tono de piel medio claro", " tono de piel medio",
          " tono de piel medio oscuro", " tono de piel oscuro" };

    private static readonly string[] EnglishSkinTones =
        { " light skin tone", " medium-light skin tone", " medium skin tone",
          " medium-dark skin tone", " dark skin tone" };

    /// <summary>
    /// Resuelve la descripción hablada de un emoji. Devuelve <see langword="false"/> si el
    /// emoji no está en el catálogo (para que el llamador pueda descartar partes ZWJ
    /// desconocidas); en ese caso <paramref name="name"/> es el fallback.
    /// </summary>
    public static bool TryResolve(string emoji, ProcessingCulture culture, out string name)
    {
        if (!SpanishNames.TryGetValue(emoji, out var spanish))
        {
            name = Fallback;
            return false;
        }

        name = culture == ProcessingCulture.English &&
               EnglishBySpanish.TryGetValue(spanish, out var english)
            ? english
            : spanish;
        return true;
    }

    /// <summary>Sufijo hablado para un tono de piel (índice 0 a 4).</summary>
    public static string SkinToneSuffix(int tone, ProcessingCulture culture) =>
        (culture == ProcessingCulture.English ? EnglishSkinTones : SpanishSkinTones)[tone];

    /// <summary>Conector para descripciones compuestas por ZWJ.</summary>
    public static string JoinParts(IEnumerable<string?> parts, ProcessingCulture culture) =>
        string.Join(culture == ProcessingCulture.English ? " and " : " y ",
            parts.Where(p => p is not null));
}
