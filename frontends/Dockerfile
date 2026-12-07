FROM node:24.23.0-alpine AS build
WORKDIR /source
COPY package*.json ./
RUN npm ci
COPY . .
RUN npm run build
FROM nginxinc/nginx-unprivileged:1.30-alpine
ARG APP=customer
ARG WEB_PATH=.
USER root
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /source/dist/${APP} /usr/share/nginx/html/${WEB_PATH}
RUN chmod 1777 /tmp
VOLUME ["/tmp"]
USER 101
EXPOSE 8080
