namespace Lector.Core.EmojiProcessing;

/// <summary>Catálogo de descripciones habladas en español para emojis frecuentes.</summary>
internal static class EmojiCatalog
{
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

    public static bool TryGetSpanish(string emoji, out string name) =>
        SpanishNames.TryGetValue(emoji, out name!);
}
