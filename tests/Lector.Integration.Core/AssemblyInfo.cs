using Xunit;

// Las pruebas de integración comparten el registro de evidencias y el contador
// estático de temporales: se ejecutan en serie para que las aserciones de
// recursos y el orden de la evidencia sean deterministas.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
