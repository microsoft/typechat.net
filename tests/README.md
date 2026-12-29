# Unit Tests

TypeChat.NET has two types of tests:
* [Unit Tests](./TypeChat.UnitTests): These run offline and do not require access to Azure/OpenAI services
* [Integration Tests](./TypeChat.IntegrationTests): These require [API keys](./TypeChat.IntegrationTests/Readme.md).

On Windows, run `dotnet test tests\TypeChat.Tests.Pre6\TypeChat.Tests.Pre6.csproj -c Release`
from the repository root to exercise the .NET Standard 2.0 libraries on .NET Framework 4.7.
These offline compatibility tests run separately from the main solution.