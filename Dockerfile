# Image digiwells/dwis.blackboard.realtime (specification 10.1, R-ENG-2): the real-time process, an OPC UA server
# on 48030 that talks to the semantic service over gRPC.
# Build: docker build -t digiwells/dwis.blackboard.realtime:dev .
# The release workflow passes the tag's version (--build-arg VERSION=1.0.0-alpha.1), so the assemblies carry it.

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG VERSION=1.0.0-dev
WORKDIR /source
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
RUN dotnet publish src/DWIS.RealTime.Host/DWIS.RealTime.Host.csproj -c Release -o /app -p:Version=${VERSION}

# The plain runtime image, not the ASP.NET one: the process serves OPC UA, not HTTP. It keeps ICU: the OPC
# Foundation stack builds its resource texts with named cultures and fails to start in invariant mode.
FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
# The base image's Ubuntu packages brought up to date at build time, so that a fix Ubuntu published after the base
# image was made is in: the release scan (Trivy, CRITICAL and HIGH with a fix) blocks the release otherwise, as it
# did on 9 December 2026 with CVE-2026-136270 in glibc.
RUN apt-get update && apt-get upgrade -y --no-install-recommends && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
# The OPC UA stack keeps its trust stores here (trusted, issuer, rejected, trustedUser, issuerUser) and, in the lab
# profile, its self-signed application certificate. The production profile, the default (specification 7, Appendix E),
# takes the deployment certificate from the PEM files named by DWIS__RealTime__Certificate__File and __KeyFile and
# the users from DWIS__RealTime__Users__File (/config/users.json) and the providers file from
# DWIS__RealTime__Providers__File (/config/providers.json, T-SEC-3); without them it refuses to start and says so.
# DWIS_PROFILE=lab runs without security (a None endpoint, anonymous users), as the Tests stack does.
RUN mkdir -p /app/pki && chown -R app:app /app/pki
ENV DWIS__RealTime__PkiRoot=/app/pki \
    DWIS__RealTime__EndpointUrl=opc.tcp://localhost:48030 \
    DWIS__RealTime__SemanticAddress=http://semantic:8081
EXPOSE 48030
USER app
ENTRYPOINT ["dotnet", "DWIS.RealTime.Host.dll"]
