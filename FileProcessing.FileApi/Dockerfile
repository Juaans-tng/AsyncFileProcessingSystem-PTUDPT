# Stage 1: Base runtime image (.NET 10 ASP.NET Core)
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080

# Khởi tạo sẵn thư mục lưu trữ và phân quyền cho shared volume
RUN mkdir -p /app/storage/uploads /app/storage/results && chmod -R 777 /app/storage

# Stage 2: Build & Publish với .NET 10 SDK
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src

COPY ["FileProcessing.Contracts/FileProcessing.Contracts.csproj", "FileProcessing.Contracts/"]
COPY ["FileProcessing.FileApi/FileProcessing.FileApi.csproj", "FileProcessing.FileApi/"]
RUN dotnet restore "FileProcessing.FileApi/FileProcessing.FileApi.csproj"

COPY ["FileProcessing.Contracts/", "FileProcessing.Contracts/"]
COPY ["FileProcessing.FileApi/", "FileProcessing.FileApi/"]
WORKDIR "/src/FileProcessing.FileApi"
RUN dotnet publish "FileProcessing.FileApi.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

# Stage 3: Final runtime image
FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "FileProcessing.FileApi.dll"]