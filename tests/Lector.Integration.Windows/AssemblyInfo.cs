using Xunit;

// El registro de evidencias y el contador de recursos son estado estático:
// las pruebas se ejecutan en serie para que la evidencia y las aserciones de
// recursos sean deterministas.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
