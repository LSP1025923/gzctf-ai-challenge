FROM python:3.13-alpine

WORKDIR /app
COPY collector.py /app/collector.py

# Numeric GID 13 matches the proxy group used by the Squid image. The process
# can read the CONNECT log but cannot modify it.
USER 65532:13

ENTRYPOINT ["python", "/app/collector.py"]
CMD ["--config", "/etc/gzctf-ai/config.json"]
