# Builds every .NET program once, then makes one small image per program.
#   docker build --target api .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
# Project files first: package restore is cached until a dependency changes.
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/PayProof.Domain/*.csproj src/PayProof.Domain/
COPY src/PayProof.Application/*.csproj src/PayProof.Application/
COPY src/PayProof.Infrastructure/*.csproj src/PayProof.Infrastructure/
COPY src/PayProof.Api/*.csproj src/PayProof.Api/
COPY src/PayProof.Worker/*.csproj src/PayProof.Worker/
COPY src/PayProof.BankSim/*.csproj src/PayProof.BankSim/
COPY tools/PayProof.Tools/*.csproj tools/PayProof.Tools/
RUN for p in src/PayProof.Api src/PayProof.Worker src/PayProof.BankSim tools/PayProof.Tools; do dotnet restore $p || exit 1; done
COPY src src
COPY tools tools
RUN dotnet publish src/PayProof.Api -c Release -o /out/api --no-restore \
 && dotnet publish src/PayProof.Worker -c Release -o /out/worker --no-restore \
 && dotnet publish src/PayProof.BankSim -c Release -o /out/banksim --no-restore \
 && dotnet publish tools/PayProof.Tools -c Release -o /out/tools --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
# The files folder must belong to the non-root user before a volume is mounted on it.
RUN mkdir -p /data/files && chown -R $APP_UID /data
USER $APP_UID

FROM runtime AS api
COPY --from=build /out/api .
ENTRYPOINT ["dotnet", "PayProof.Api.dll"]

FROM runtime AS worker
COPY --from=build /out/worker .
ENTRYPOINT ["dotnet", "PayProof.Worker.dll"]

FROM runtime AS banksim
COPY --from=build /out/banksim .
ENTRYPOINT ["dotnet", "PayProof.BankSim.dll"]

FROM runtime AS tools
COPY --from=build /out/tools .
ENTRYPOINT ["dotnet", "PayProof.Tools.dll"]
