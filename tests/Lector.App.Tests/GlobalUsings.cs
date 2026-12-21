// Utilidades compartidas de todas las suites (esperas acotadas, señales, temporales).
global using Lector.TestSupport;

// Las pruebas de presentación ya no dependen de MAUI: Lector.Presentation define
// sus propios puertos de plataforma y comandos (ICommand de la BCL). Este archivo
// se conserva sin usings globales de MAUI para que la suite compile solo con
// Lector.Core, Lector.Presentation y Lector.Shared.
