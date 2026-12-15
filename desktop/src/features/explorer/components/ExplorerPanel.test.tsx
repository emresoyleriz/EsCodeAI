import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { makeNode, makeRepo, makeWorkspace } from '../../../test/factories';
import { resetStores } from '../../../test/resetStores';
import { useEditorStore } from '../../editor/store';
import { useGitStore } from '../../git/store';
import { addressTree } from '../roots';
import { useWorkspaceStore } from '../store';
import { ExplorerPanel } from './ExplorerPanel';

function openTwoRoots() {
  const workspace = makeWorkspace(['api', 'mobil']);
  const tree = addressTree(
    makeNode('', [
      makeNode('', [makeNode('src', [makeNode('src/a.cs')]), makeNode('README.md')], {
        name: 'api',
        rootId: 'root-api',
        rootPath: '/ws/api'
      }),
      makeNode('', [makeNode('README.md')], { name: 'mobil', rootId: 'root-mobil', rootPath: '/ws/mobil' })
    ])
  );
  useWorkspaceStore.setState({ workspaceId: workspace.id, roots: workspace.roots, workspacePath: '/ws/api', tree });
  useGitStore.setState({ repos: [makeRepo('api'), makeRepo('mobil', { branch: 'develop' })] });
}

beforeEach(() => {
  vi.restoreAllMocks();
  resetStores();
});

describe('ExplorerPanel', () => {
  it('shows one collapsible section per root, with the branch in its heading', async () => {
    openTwoRoots();

    render(<ExplorerPanel />);

    expect(screen.getAllByRole('region').map((r) => r.getAttribute('aria-label'))).toEqual([
      'Project api',
      'Project mobil'
    ]);
    const api = within(screen.getByRole('region', { name: 'Project api' }));
    const mobil = within(screen.getByRole('region', { name: 'Project mobil' }));
    expect(api.getByRole('button', { name: /^api/ })).toHaveTextContent('main');
    expect(mobil.getByRole('button', { name: /^mobil/ })).toHaveTextContent('develop');
    // Subfolders start collapsed by default; expanding `src` reveals `a.cs`.
    expect(api.queryByText('a.cs')).not.toBeInTheDocument();
    await userEvent.click(api.getByText('src'));
    expect(api.getByText('a.cs')).toBeInTheDocument();
    expect(mobil.getByText('README.md')).toBeInTheDocument();

    await userEvent.click(api.getByRole('button', { name: /^api/ }));

    expect(api.getByRole('button', { name: /^api/ })).toHaveAttribute('aria-expanded', 'false');
    expect(api.queryByText('a.cs')).not.toBeInTheDocument();
    expect(mobil.getByText('README.md')).toBeInTheDocument();
  });

  it('opens a file of the root it was clicked in, even when both roots have a file of that name', async () => {
    openTwoRoots();
    const openFile = vi.fn().mockResolvedValue(undefined);
    useEditorStore.setState({ openFile });
    render(<ExplorerPanel />);

    await userEvent.click(within(screen.getByRole('region', { name: 'Project mobil' })).getByText('README.md'));

    expect(openFile).toHaveBeenCalledExactlyOnceWith('mobil:README.md');
  });

  it('"Workspace\'e klasör ekle" and "Klasörü workspace\'ten çıkar" call the workspace actions', async () => {
    openTwoRoots();
    const addFolderPicker = vi.fn().mockResolvedValue(undefined);
    const removeRoot = vi.fn().mockResolvedValue(undefined);
    useWorkspaceStore.setState({ addFolderPicker, removeRoot });
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    render(<ExplorerPanel />);

    await userEvent.click(screen.getByRole('button', { name: "Workspace'e klasör ekle" }));
    await userEvent.click(screen.getByRole('button', { name: "Klasörü workspace'ten çıkar: mobil" }));

    expect(addFolderPicker).toHaveBeenCalledTimes(1);
    expect(removeRoot).toHaveBeenCalledExactlyOnceWith('root-mobil');
  });

  it('does not remove a root when the confirmation is declined', async () => {
    openTwoRoots();
    const removeRoot = vi.fn();
    useWorkspaceStore.setState({ removeRoot });
    vi.spyOn(window, 'confirm').mockReturnValue(false);
    render(<ExplorerPanel />);

    await userEvent.click(screen.getByRole('button', { name: "Klasörü workspace'ten çıkar: api" }));

    expect(removeRoot).not.toHaveBeenCalled();
  });

  it('"New File" without a selection creates in the first root, and in the selected root after one is picked', async () => {
    openTwoRoots();
    const createFile = vi.fn().mockResolvedValue(undefined);
    useWorkspaceStore.setState({ createFile });
    render(<ExplorerPanel />);

    await userEvent.click(screen.getByRole('button', { name: /^New File in '/ }));
    await userEvent.type(screen.getByRole('textbox', { name: 'New file name' }), 'first.ts{Enter}');
    await userEvent.click(within(screen.getByRole('region', { name: 'Project mobil' })).getByText('README.md'));
    await userEvent.click(screen.getByRole('button', { name: /^New File in '/ }));
    await userEvent.type(screen.getByRole('textbox', { name: 'New file name' }), 'second.ts{Enter}');

    expect(createFile.mock.calls.map((c) => c[0])).toEqual(['api:first.ts', 'mobil:second.ts']);
  });

  it('a single folder shows its root header and keeps subfolders collapsed by default', async () => {
    useWorkspaceStore.setState({
      workspacePath: '/ws',
      tree: makeNode('', [makeNode('src', [makeNode('src/a.ts')]), makeNode('README.md')])
    });

    render(<ExplorerPanel />);

    expect(screen.getByRole('region', { name: 'Project ws' })).toBeInTheDocument();
    expect(screen.getByText('README.md')).toBeInTheDocument();
    expect(screen.queryByText('a.ts')).not.toBeInTheDocument();
    await userEvent.click(screen.getByText('src'));
    expect(screen.getByText('a.ts')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Klasörü workspace'ten çıkar/ })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: "Workspace'e klasör ekle" })).toBeInTheDocument();
  });
});
