FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:e4f02c02f087efd118ac2d279306df7ef2c686945dd9e42e53a5666564830cd7
WORKDIR /app
COPY RuntimeProbe.dll RuntimeProbe.deps.json RuntimeProbe.runtimeconfig.json Microsoft.Extensions.AI.Abstractions.dll ./
COPY wwwroot/ ./wwwroot/
USER ${APP_UID}
ENTRYPOINT ["dotnet", "RuntimeProbe.dll"]
CMD ["--serve"]
