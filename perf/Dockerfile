FROM grafana/k6:0.55.0
USER root
RUN mkdir -p /perf/results && chmod 777 /perf/results
COPY payments-load.js /perf/payments-load.js
USER 12345
