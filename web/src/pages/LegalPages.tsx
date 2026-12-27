import type { ReactNode } from 'react'
import { Link } from 'react-router'

// Day 9: public pages that Google's YouTube API audit and the Google sign-in screen link to.
// They describe what SignalDesk actually does; keep them in step with the code.

const updated = '27 December 2026'
const contact = 'hello@narasimhasn.com'
const youTubeTerms = 'https://www.youtube.com/t/terms'
const googlePrivacy = 'https://policies.google.com/privacy'
const googlePermissions = 'https://security.google.com/settings/security/permissions'
const userDataPolicy = 'https://developers.google.com/terms/api-services-user-data-policy'

function A({ href, children }: { href: string; children: ReactNode }) {
  return <a href={href} target="_blank" rel="noreferrer" className="text-brand underline">{children}</a>
}

function Page({ title, children }: { title: string; children: ReactNode }) {
  return (
    <main className="mx-auto max-w-3xl px-5 py-10 leading-relaxed">
      <p className="mb-6 text-lg font-semibold tracking-tight"><Link to="/">Signal<span className="text-brand">Desk</span></Link></p>
      <h1 className="text-2xl font-semibold">{title}</h1>
      <p className="mt-1 text-sm text-muted">Last updated {updated}</p>
      <div className="mt-6 space-y-5 [&_h2]:mt-8 [&_h2]:text-lg [&_h2]:font-semibold [&_li]:ml-5 [&_li]:list-disc">{children}</div>
      <p className="mt-10 border-t border-line pt-4 text-sm text-muted">
        <Link to="/privacy" className="underline">Privacy policy</Link> · <Link to="/terms" className="underline">Terms of service</Link> · {contact}
      </p>
    </main>
  )
}

export function PrivacyPage() {
  return (
    <Page title="Privacy policy">
      <p>
        SignalDesk is a content tool run by Narasimha Murthy SN (sole proprietor, India). Its assistant, Echo, collects public AI news,
        drafts LinkedIn posts and short videos, and publishes them to the operator's own accounts only after the account owner approves
        each one. Questions about this policy: <a className="text-brand underline" href={`mailto:${contact}`}>{contact}</a>.
      </p>

      <h2>YouTube and Google data</h2>
      <p>
        SignalDesk uses YouTube API Services. By connecting a YouTube channel you also agree to the <A href={youTubeTerms}>YouTube Terms of
        Service</A>, and Google's handling of your data is described in the <A href={googlePrivacy}>Google Privacy Policy</A>.
      </p>
      <p>When the owner of a workspace clicks <em>Connect YouTube</em>, SignalDesk asks Google for three permissions and uses them only as follows:</p>
      <ul>
        <li><strong>Upload videos</strong> (youtube.upload): to upload a Short that the owner has approved in SignalDesk, with its title,
          description, tags, privacy setting and the label for altered or synthetic content. Nothing is uploaded without that approval.</li>
        <li><strong>View your YouTube account</strong> (youtube.readonly): to read the connected channel's id and name (shown in Settings), the
          list of its playlists (to choose one in Settings), the privacy and processing status of the videos published from
          SignalDesk (every half hour while a video is still private), and, once a day, their views, likes and number of comments and the
          channel's subscriber count. These are shown to the members of the
          workspace on the Metrics page and in the owner's reports.</li>
        <li><strong>Manage your YouTube account</strong> (youtube): only to set the uploaded Short's thumbnail and add it to the playlist the
          owner chose in Settings. YouTube offers no narrower permission for adding a video to a playlist. SignalDesk makes no other changes
          to the channel, its videos, playlists or settings.</li>
      </ul>
      <p>
        SignalDesk stores the channel id and name, a Google refresh token, for each upload the video id, link, privacy setting and times,
        and the daily numbers listed above. The token is encrypted in the database and never shown in the app or sent to the browser.
        SignalDesk shows YouTube's numbers as YouTube gives them for each video, and adds up the views, likes and comments of the videos
        published from it. It does not mix them with other platforms' numbers or work out rates, scores or estimates from them. It does not read the text of comments, who the subscribers are, YouTube Analytics or any other channel's data. It does not
        use YouTube data for advertising or to train AI models, and does not sell it. The data is stored with SignalDesk's hosting and
        database providers, and reports go to the owner through Telegram and email. SignalDesk's use of information received from Google APIs adheres to the <A href={userDataPolicy}>Google API Services
        User Data Policy</A>, including the Limited Use requirements.
      </p>

      <h2>Removing access and deleting data</h2>
      <ul>
        <li>In SignalDesk, Settings → Channels → <em>Disconnect</em> next to YouTube asks Google to revoke
          the token and at once deletes it, together with the stored YouTube numbers.</li>
        <li>You can also remove SignalDesk at any time from your Google account's <A href={googlePermissions}>security settings (third-party access)</A>.
          SignalDesk then deletes the stored YouTube numbers within 30 days.</li>
        <li>When a video is deleted on YouTube, its stored numbers are deleted at the next daily reading.</li>
        <li>To have the remaining upload records (video ids and links) deleted, email {contact}; they are deleted within 7 days.
          Records of uploads are otherwise kept while the workspace exists, so the owner can see what was published.</li>
      </ul>

      <h2>Other data</h2>
      <ul>
        <li><strong>Sign-in:</strong> name, email and a hashed password for each SignalDesk user; the session is kept in your browser.</li>
        <li><strong>News and drafts:</strong> public articles and feeds, and the drafts, edits and approvals made in SignalDesk.</li>
        <li><strong>Other connected accounts:</strong> LinkedIn (to post as the member who connected it) and Instagram (to read the connected
          professional account's id and username, check its daily publishing limit, publish approved Shorts as Reels with Instagram's AI info label, and read, once
          a day, those Reels' numbers and the follower count), handled the same way: encrypted tokens, publishing only after approval, scheduled posts checked again at their time.</li>
        <li><strong>Service providers</strong> that process data for SignalDesk: Google Gemini (writing and checking drafts), ElevenLabs (voice
          and lip-sync for the operator's own recorded voice and face), Cloudflare R2 (storing finished videos), Telegram (approval messages to
          the operator), and the hosting and database providers.</li>
      </ul>
      <p>SignalDesk does not knowingly collect data from children and is not directed at them.</p>

      <h2>Changes</h2>
      <p>Changes to this policy are published on this page with a new date.</p>
    </Page>
  )
}

export function TermsPage() {
  return (
    <Page title="Terms of service">
      <p>
        These terms cover the use of SignalDesk, a content tool run by Narasimha Murthy SN (sole proprietor, India). Contact:{' '}
        <a className="text-brand underline" href={`mailto:${contact}`}>{contact}</a>.
      </p>
      <h2>YouTube</h2>
      <p>
        SignalDesk uses YouTube API Services. By connecting a YouTube channel to SignalDesk you agree to be bound by the{' '}
        <A href={youTubeTerms}>YouTube Terms of Service</A>. How SignalDesk handles your data is set out in the{' '}
        <Link to="/privacy" className="text-brand underline">SignalDesk privacy policy</Link>, and Google's in the{' '}
        <A href={googlePrivacy}>Google Privacy Policy</A>.
      </p>
      <h2>Your content and approvals</h2>
      <ul>
        <li>Drafts are written by an AI assistant and can contain mistakes. You review and approve each post or video before it is published,
          and you are responsible for what you approve.</li>
        <li>You must have the right to publish to every account you connect, and to use any voice or likeness in your videos.</li>
        <li>Videos made with an AI voice or lip-sync are uploaded with YouTube's altered or synthetic content label.</li>
      </ul>
      <h2>Access</h2>
      <p>
        Access is by invitation. The demo login is read-only and shows fictional workspaces. Accounts that misuse SignalDesk or the connected
        platforms can be removed. You can disconnect any channel at any time in Settings.
      </p>
      <h2>No warranty</h2>
      <p>SignalDesk is provided as is, without warranties. To the extent the law allows, the operator is not liable for indirect losses or for
        actions taken by the connected platforms.</p>
      <h2>Changes</h2>
      <p>Changes to these terms are published on this page with a new date.</p>
    </Page>
  )
}
