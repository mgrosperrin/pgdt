// node eng/marketplace-credential.mjs <publisher>
// Writes a credential of the Visual Studio Marketplace, valid 15 minutes, in exchange for the identity of this GitHub job.
// The owner allows it with a Trusted Publishing policy of the publisher. vsce does this itself with --oidc; tfx does not
// yet, but takes the credential as a personal access token.

const audience = 'marketplace.visualstudio.com';
const [publisher] = process.argv.slice(2);
const { ACTIONS_ID_TOKEN_REQUEST_URL: url, ACTIONS_ID_TOKEN_REQUEST_TOKEN: token } = process.env;

async function call(what, address, options) {
  const response = await fetch(address, options);
  if (!response.ok) throw new Error(`${what}: ${response.status} ${response.statusText}`);
  return response.json();
}

try {
  if (!publisher || !url || !token) throw new Error('It needs a publisher, and a job of GitHub Actions with the permission "id-token: write"');
  const request = new URL(url);
  request.searchParams.set('audience', audience);
  const { value } = await call('GitHub gave no identity', request, { headers: { Authorization: `Bearer ${token}` } });
  const { credential } = await call(`The Marketplace refused this workflow for the publisher ${publisher}. Look at its Trusted Publishing policy`,
    `https://${audience}/_apis/gallery/token?api-version=7.2-preview.1`, {
      method: 'POST',
      headers: { Accept: 'application/json', Authorization: `FederatedToken ${value}`, 'Content-Type': 'application/json' },
      body: JSON.stringify({ publisherName: publisher }),
    });
  if (!credential) throw new Error('The Marketplace gave no credential');
  process.stdout.write(credential);
} catch (error) {
  console.error(`::error::${error.message}`);
  process.exitCode = 1;
}
