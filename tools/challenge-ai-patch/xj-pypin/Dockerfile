FROM 4c69/xj-pypin:3.8-fixed

COPY flag-entrypoint.sh /usr/local/bin/flag-entrypoint.sh
RUN chmod 0755 /usr/local/bin/flag-entrypoint.sh

# 保留原 CMD（python app.py），仅替换入口以支持 /flag 落盘。
ENTRYPOINT ["/usr/local/bin/flag-entrypoint.sh"]
CMD ["python", "app.py"]
