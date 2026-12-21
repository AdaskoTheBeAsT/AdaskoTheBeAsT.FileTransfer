ARG NODE_IMAGE=node:24-bookworm-slim
ARG NGINX_IMAGE=nginxinc/nginx-unprivileged:1.27-alpine

FROM ${NODE_IMAGE} AS build
ARG APP_NAME=ui-list
WORKDIR /workspace

COPY react/package.json react/yarn.lock react/.yarnrc.yml ./
COPY react/.yarn/ ./.yarn/
RUN node .yarn/releases/yarn-4.19.0.cjs install --immutable

COPY react/ ./
RUN node .yarn/releases/yarn-4.19.0.cjs nx build "${APP_NAME}" \
    && test -d "/workspace/dist/apps/${APP_NAME}"

FROM ${NGINX_IMAGE}
ARG APP_NAME=ui-list
USER root
COPY docker/nginx.conf /etc/nginx/nginx.conf
COPY docker/start-frontend.sh /usr/local/bin/start-frontend.sh
RUN sed -i 's/\r$//' /usr/local/bin/start-frontend.sh \
    && chmod 755 /usr/local/bin/start-frontend.sh \
    && rm -rf /usr/share/nginx/html/*
COPY --from=build /workspace/dist/apps/${APP_NAME}/ /usr/share/nginx/html/
USER 101
EXPOSE 8080
ENTRYPOINT ["/usr/local/bin/start-frontend.sh"]
