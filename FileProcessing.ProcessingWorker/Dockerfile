# Stage 1: Base runtime image (.NET 10 Runtime)
FROM mcr.microsoft.com/dotnet/runtime:10.0 AS base
WORKDIR /app

# Khởi tạo sẵn thư mục lưu trữ và phân quyền cho shared volume
RUN mkdir -p /app/storage/uploads /app/storage/results && chmod -R 777 /app/storage

# Stage 2: Build & Publish với .NET 10 SDK
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Debug
WORKDIR /src

COPY ["FileProcessing.Contracts/FileProcessing.Contracts.csproj", "FileProcessing.Contracts/"]
COPY ["FileProcessing.ProcessingWorker/FileProcessing.ProcessingWorker.csproj", "FileProcessing.ProcessingWorker/"]
RUN dotnet restore "FileProcessing.ProcessingWorker/FileProcessing.ProcessingWorker.csproj"

COPY ["FileProcessing.Contracts/", "FileProcessing.Contracts/"]
COPY ["FileProcessing.ProcessingWorker/", "FileProcessing.ProcessingWorker/"]
WORKDIR "/src/FileProcessing.ProcessingWorker"
RUN dotnet publish "FileProcessing.ProcessingWorker.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

# Stage 3: Final runtime image
FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "FileProcessing.ProcessingWorker.dll"]