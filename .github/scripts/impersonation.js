module.exports = async ({ github, context, core }) => {
  const ownerId = 195697851;
  const target = "klobratic";

  const normalize = login => {
    let s = login.toLowerCase().replace(/[-_]/g, "");
    s = s.replace(/rn/g, "m").replace(/vv/g, "w");
    s = s.replace(/0/g, "o").replace(/[1i]/g, "l").replace(/5/g, "s").replace(/3/g, "e").replace(/4/g, "a");
    return s.replace(/(.)\1+/g, "$1");
  };
  const distance = (a, b) => {
    const d = Array.from({ length: a.length + 1 }, (_, i) => [i, ...Array(b.length).fill(0)]);
    for (let j = 1; j <= b.length; j++) d[0][j] = j;
    for (let i = 1; i <= a.length; i++)
      for (let j = 1; j <= b.length; j++)
        d[i][j] = Math.min(d[i - 1][j] + 1, d[i][j - 1] + 1, d[i - 1][j - 1] + (a[i - 1] === b[j - 1] ? 0 : 1));
    return d[a.length][b.length];
  };

  const key = normalize(target);
  const isLookalike = user => {
    if (!user || user.id === ownerId || user.type === "Bot") return false;
    const name = normalize(user.login);
    return name.includes(key) || name.includes("klobrat") || distance(name, key) <= 1;
  };
  const { owner, repo } = context.repo;
  const shutDown = async (number, isPull) => {
    if (isPull)
      await github.rest.pulls.update({ owner, repo, pull_number: number, state: "closed" });
    else
      await github.rest.issues.update({ owner, repo, issue_number: number, state: "closed", state_reason: "not_planned" });
    await github.rest.issues.lock({ owner, repo, issue_number: number, lock_reason: "spam" });
  };

  if (context.eventName === "workflow_dispatch") {
    const issues = await github.paginate(github.rest.issues.listForRepo, { owner, repo, state: "all", per_page: 100 });
    for (const item of issues)
      if (isLookalike(item.user) && !item.locked) {
        core.notice(`Closed #${item.number} by ${item.user.login}`);
        await shutDown(item.number, !!item.pull_request);
      }
    const comments = await github.paginate(github.rest.issues.listCommentsForRepo, { owner, repo, per_page: 100 });
    for (const comment of comments)
      if (isLookalike(comment.user)) {
        core.notice(`Deleted comment ${comment.id} by ${comment.user.login}`);
        await github.rest.issues.deleteComment({ owner, repo, comment_id: comment.id });
      }
    const reviews = await github.paginate(github.rest.pulls.listReviewCommentsForRepo, { owner, repo, per_page: 100 });
    for (const comment of reviews)
      if (isLookalike(comment.user)) {
        core.notice(`Deleted review comment ${comment.id} by ${comment.user.login}`);
        await github.rest.pulls.deleteReviewComment({ owner, repo, comment_id: comment.id });
      }
    return true;
  }

  const actor = context.payload.sender;
  if (!isLookalike(actor)) return false;

  core.notice(`Blocked impersonation attempt by ${actor.login} (${actor.id})`);
  if (context.eventName === "issue_comment") {
    await github.rest.issues.deleteComment({ owner, repo, comment_id: context.payload.comment.id });
    return true;
  }

  const number = (context.payload.issue || context.payload.pull_request).number;
  await shutDown(number, context.eventName === "pull_request_target");
  return true;
};
