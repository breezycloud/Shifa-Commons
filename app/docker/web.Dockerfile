# Production non-root Nginx container for any Shifa Commons Flutter Web flavour.
# Build web bundles first with: ./app/tool/build_web_all.sh
# Example:
#   docker build -f app/docker/web.Dockerfile --build-arg FLAVOUR_DIR=build/web -t shifa-commons-web-patient app
FROM nginx:alpine

ARG FLAVOUR_DIR=build/web
ARG APP_TITLE="Shifa Commons"

LABEL org.opencontainers.image.title="${APP_TITLE}" \
      org.opencontainers.image.vendor="Shifa Commons" \
      org.opencontainers.image.description="Shifa Commons Digital Public Infrastructure Web Portal"

# Configure official nginx:alpine to run cleanly as non-root user nginx on port 8080
RUN sed -i 's|/run/nginx.pid|/tmp/nginx.pid|g; s|^user  nginx;|# user nginx;|g' /etc/nginx/nginx.conf \
 && mkdir -p /var/cache/nginx/client_temp /var/cache/nginx/proxy_temp /var/cache/nginx/fastcgi_temp /var/cache/nginx/uwsgi_temp /var/cache/nginx/scgi_temp \
 && chown -R nginx:nginx /var/cache/nginx /etc/nginx/conf.d /usr/share/nginx/html

COPY --chown=nginx:nginx docker/nginx.conf /etc/nginx/conf.d/default.conf
COPY --chown=nginx:nginx ${FLAVOUR_DIR}/ /usr/share/nginx/html/

USER nginx
EXPOSE 8080

HEALTHCHECK --interval=15s --timeout=3s --start-period=5s --retries=3 \
  CMD wget -qO- http://127.0.0.1:8080/healthz || exit 1
