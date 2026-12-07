FROM mcr.microsoft.com/dotnet/sdk:10.0.404 AS build
ARG PROJECT=Shop.Catalog
WORKDIR /source
COPY Directory.Build.props global.json ./
COPY src/ src/
RUN dotnet restore src/${PROJECT}/${PROJECT}.csproj --locked-mode
RUN dotnet publish src/${PROJECT}/${PROJECT}.csproj -c Release --no-restore -o /out /p:UseAppHost=false
FROM mcr.microsoft.com/dotnet/aspnet:10.0.15
ARG PROJECT=Shop.Catalog
WORKDIR /app
COPY --from=build /out .
COPY certs/rds.pem /app/certs/rds.pem
ENV ASPNETCORE_HTTP_PORTS=8080
ENV SHOP_ASSEMBLY=${PROJECT}.dll
RUN chmod 1777 /tmp
# ECS copies this image path's permissions into its matching task volume.
VOLUME ["/tmp"]
USER $APP_UID
EXPOSE 8080
# exec makes dotnet the signal-receiving process after this tiny launch shell.
ENTRYPOINT ["sh","-c","exec dotnet \"$SHOP_ASSEMBLY\""]
