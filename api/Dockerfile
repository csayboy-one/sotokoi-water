# ---- build stage: compile the API ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY *.csproj ./
RUN dotnet restore
COPY . .
RUN dotnet publish -c Release -o /app --no-restore

# ---- run stage: only the runtime and the compiled API ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0
# fonts so QuestPDF can draw text inside the container
RUN apt-get update \
 && apt-get install -y --no-install-recommends fonts-dejavu-core fontconfig \
 && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
# Cloud Run sends traffic to port 8080, the .NET default
ENTRYPOINT ["dotnet", "Sotokoi.Api.dll"]
