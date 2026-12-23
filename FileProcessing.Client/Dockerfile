FROM mcr.microsoft.com/dotnet/runtime:10.0 AS base
WORKDIR /app

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src

COPY ["FileProcessing.Contracts/FileProcessing.Contracts.csproj", "FileProcessing.Contracts/"]
COPY ["FileProcessing.Client/FileProcessing.Client.csproj", "FileProcessing.Client/"]
RUN dotnet restore "FileProcessing.Client/FileProcessing.Client.csproj"

COPY ["FileProcessing.Contracts/", "FileProcessing.Contracts/"]
COPY ["FileProcessing.Client/", "FileProcessing.Client/"]
WORKDIR "/src/FileProcessing.Client"
RUN dotnet publish "FileProcessing.Client.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "FileProcessing.Client.dll"]