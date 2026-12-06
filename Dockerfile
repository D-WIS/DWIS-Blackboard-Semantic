# Image digiwells/dwis.blackboard.semantic (specification 10.1, R-ENG-2).
# Build: docker build -t digiwells/dwis.blackboard.semantic:dev .
# The release workflow passes the tag's version (--build-arg VERSION=1.0.0-alpha.1), so the assemblies carry it.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG VERSION=1.0.0-dev
WORKDIR /source
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
RUN dotnet publish src/DWIS.Semantic.Host/DWIS.Semantic.Host.csproj -c Release -o /app -p:Version=${VERSION}

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .
# The HTTP API on 8080 and the gRPC service on 8081 (HTTP/2 without TLS needs a port of its own: without TLS
# there is no protocol negotiation, so Kestrel serves HTTP/2 only on an endpoint that is HTTP/2 only). Both
# come from the Kestrel section of appsettings.json. The production profile, the default (specification 7,
# Appendix E, decision D-72), serves both over TLS from the PEM files named by DWIS__Semantic__Certificate__File
# and __KeyFile, requires a client certificate, and reaches the store over https:// with the user of
# DWIS__Store__Username and the password file DWIS__Store__PasswordFile, and reads the providers file named by
# DWIS__Semantic__Providers__File (/config/providers.json, T-SEC-3); without them it refuses to start and says so.
# DWIS_PROFILE=lab runs plain HTTP everywhere, as the Tests stack does.
EXPOSE 8080 8081
USER app
ENTRYPOINT ["dotnet", "DWIS.Semantic.Host.dll"]
