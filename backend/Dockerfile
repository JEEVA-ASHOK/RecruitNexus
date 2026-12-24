# Build Stage
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build-env
WORKDIR /app

# Copy csproj and restore dependencies
COPY *.csproj ./
RUN dotnet restore

# Copy remaining code and publish
COPY . ./
RUN dotnet publish -c Release -o out

# Runtime Stage
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build-env /app/out .

# Expose default port 5000 locally and bind dynamically to Render's PORT when provided
EXPOSE 5000

ENTRYPOINT ["sh", "-c", "exec dotnet backend.dll --urls http://0.0.0.0:${PORT:-5000}"]
