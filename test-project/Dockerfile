FROM alpine:3.19
HEALTHCHECK --interval=5s --timeout=2s --retries=3 CMD pgrep -x sleep || exit 1
CMD ["sleep", "infinity"]
