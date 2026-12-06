FROM python:3.12-slim
WORKDIR /app
COPY presence_server.py .
ENV PORT=8080 DATA_FILE=/data/presence_data.json
VOLUME /data
EXPOSE 8080
CMD ["python", "presence_server.py"]
