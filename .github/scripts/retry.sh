for attempt in 1 2 3 4 5; do
  "$@" && exit 0
  echo "Attempt $attempt failed: $*"
  sleep $((attempt * 15))
done
exit 1
